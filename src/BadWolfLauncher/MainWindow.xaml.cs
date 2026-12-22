using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BadWolfLauncher.Core;
using BadWolfLauncher.Controls;
using BadWolfLauncher.Dialogs;
using BadWolfLauncher.Services;
using BadWolfLauncher.ViewModels;
using Forms = System.Windows.Forms;

namespace BadWolfLauncher;

public partial class MainWindow : Window, IDisposable
{
    private readonly MainViewModel _model;
    private readonly LaunchPlanner _planner;
    private readonly Func<LaunchPlan, bool> _launch;
    private readonly Func<string, CancellationToken, Task> _fetchGit;
    private readonly Action<string>? _showError;
    private readonly Func<SystemPowerAction, Task> _executePowerAction;
    private readonly Func<string, bool> _confirmPowerAction;
    private bool _powerActionPending;
    private readonly WebsiteForegroundHandoff? _websiteFocus;
    private readonly WebsiteFaviconService? _favicons;
    private readonly HashSet<string> _pendingFaviconOrigins = new(StringComparer.Ordinal);
    private readonly Func<Shortcut, System.Collections.Generic.IReadOnlyList<RecentDocument>> _recentDocuments;
    private readonly WindowsStartup _startup = new();
    private GlobalHotkey? _hotkey;
    private WindowsKeyHook? _windowsKey;
    private WindowsKeyDiagnostics? _winDiagnostics;
    private WebsiteFocusTrace? _websiteFocusTrace;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private Forms.ContextMenuStrip? _menu;
    private const string DragFormat = "BadWolfLauncher.TreeItem";
    private TreeRowViewModel? _dragCandidate;
    private Point _dragStart;
    private ListBoxItem? _dropIndicator;
    private bool _dragging;
    private long _lastScroll;
    private int _zoomWheelRemainder;
    private DispatcherOperation? _pendingFilterFocus;
    private Guid? _lastClicked;
    private MouseButton? _lastButton;
    private bool _exiting;
    private bool _disposed;
    private bool _loadingRecentFiles;
    private bool _discardRecentFiles;
    private CancellationTokenSource? _gitFetchCancellation;
    private int _visibilityGeneration;
    private bool _backgroundClickThrough;
    private int _backgroundClickGeneration;

    internal bool IsLoadingRecentFiles => _loadingRecentFiles;
    internal bool IsFetchingGit => _gitFetchCancellation is not null;
    private bool IsBusy => _loadingRecentFiles || IsFetchingGit || _powerActionPending || ProcessPanel?.IsWorking == true;

    internal MainWindow(MainViewModel model, Func<LaunchPlan, bool>? launch = null,
        Func<Shortcut, System.Collections.Generic.IReadOnlyList<RecentDocument>>? recentDocuments = null,
        WebsiteForegroundHandoff? websiteFocus = null, WebsiteFaviconService? favicons = null,
        Func<string, CancellationToken, Task>? fetchGit = null, Action<string>? showError = null,
        Func<SystemPowerAction, Task>? executePowerAction = null, Func<string, bool>? confirmPowerAction = null)
    {
        _model = model;
        _favicons = favicons;
        _launch = launch ?? WindowsLauncher.Launch;
        _fetchGit = fetchGit ?? GitFetchService.FetchAsync;
        _showError = showError;
        _executePowerAction = executePowerAction ?? WindowsPowerActions.ExecuteAsync;
        _confirmPowerAction = confirmPowerAction ?? Confirm;
        // Injected launch delegates in smoke tests must not activate a real
        // browser. Production uses the native adapter.
        _websiteFocus = websiteFocus ?? (launch is null ? new WebsiteForegroundHandoff(new NativeWebsiteFocusApi()) : null);
        _recentDocuments = recentDocuments ?? RecentDocuments.Read;
        _planner = new LaunchPlanner(new WindowsLauncher(() => _model.Settings));
        ThemeManager.Apply(_model.Settings.Theme);
        InitializeComponent();
        HeaderVersion.Text = VersionLabel;
        UpdateThemeButton();
        DataContext = model;
        ProcessPanel.Configure(model, Confirm, ShowError);
        DailyNotes.Configure(model.DailyNotesPath, Confirm);
        ApplyBackgroundTransparency(model.Settings.BackgroundTransparencyPercent, model.Settings.AllowBackgroundClickThrough);
        ApplyZoom();
        _model.Error += ShowError;
        _model.PropertyChanged += Model_PropertyChanged;
        IsVisibleChanged += Window_IsVisibleChanged;
        AddHandler(Keyboard.PreviewKeyUpEvent, new KeyEventHandler(ObserveWinKey), true);
        AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(ObserveWinKey), true);
    }

    internal static string VersionLabel
    {
        get
        {
            var assembly = typeof(MainWindow).Assembly;
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion.Split('+')[0] ?? assembly.GetName().Version!.ToString(3);
            return "v" + version;
        }
    }

    internal static System.Drawing.Icon LoadTrayIcon()
    {
        var uri = new Uri("pack://application:,,,/BadWolfLauncher;component/Assets/BadWolfLauncher.ico");
        using var stream = System.Windows.Application.GetResourceStream(uri)?.Stream
            ?? throw new InvalidOperationException("The launcher icon resource is unavailable.");
        using var icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        return (System.Drawing.Icon)icon.Clone();
    }

    internal void InitializeBackground()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var diagnosticPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BadWolfLauncher", "windows-key-diagnostics.log");
        _winDiagnostics = new WindowsKeyDiagnostics(diagnosticPath);
        _websiteFocusTrace = new WebsiteFocusTrace(Dispatcher,
            NativeWebsiteFocusApi.DescribeForeground, TraceWebsiteFocus);
        _winDiagnostics.Write($"START build={typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} " +
            $"pid={Environment.ProcessId} OS={Environment.OSVersion.Version} main=0x{handle.ToInt64():X} " +
            $"keyboardBackend=WH_KEYBOARD_LL modifierHotkey={_model.Settings.EnableModifierHotkey}");

        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Open BadWolfLauncher", null, (_, _) => Dispatcher.BeginInvoke(new Action(ShowLauncher)));
        _menu.Items.Add("Settings", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => { ShowLauncher(); ShowSettings(); })));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitLauncher)));
        _trayIcon = LoadTrayIcon();
        _tray = new Forms.NotifyIcon
        {
            Text = "BadWolfLauncher",
            Icon = _trayIcon,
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
        try { EnsureGlobalHotkey(); }
        catch (Exception ex)
        {
            _winDiagnostics?.Write("Configured hotkey registration failed: " + ex.Message);
            warnings.Add("Hotkey: " + ex.Message);
        }
        try { EnsureWindowsKeyHook(); }
        catch (Exception ex) { warnings.Add("Windows key: " + ex.Message); }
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
        FocusFilter();
    }

    private void HideLauncher()
    {
        PowerButton.ContextMenu.IsOpen = false;
        _lastClicked = null;
        _lastButton = null;
        _dragCandidate = null;
        if (IsVisible) Hide();
    }

    private void ExitLauncher()
    {
        _exiting = true;
        System.Windows.Application.Current.Shutdown();
    }

    internal void EnsureGlobalHotkey()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("The launcher window could not be initialized.");
        _hotkey ??= new GlobalHotkey(source, () =>
        {
            _winDiagnostics?.Write("UI configured hotkey activation");
            _ = Dispatcher.BeginInvoke(new Action(ShowLauncher));
        });
        _hotkey.Register(_model.Settings.Hotkey);
    }

    internal void EnsureWindowsKeyHook()
    {
        if (_disposed || _exiting) return;
        try
        {
            if (_windowsKey is null)
            {
                var handle = new WindowInteropHelper(this).EnsureHandle();
                _windowsKey = new WindowsKeyHook(handle, () => Dispatcher.BeginInvoke(
                    DispatcherPriority.Input, new Action(() =>
                    {
                        var allowed = _windowsKey?.IsForegroundWindow == true && IsVisible && !_disposed && !_exiting;
                        _winDiagnostics?.Write($"UI queued toggle allowed={allowed} active={IsActive} busy={IsBusy} dragging={_dragging} {_windowsKey?.WindowState}");
                        if (allowed) ToggleRecentOrder();
                    })), _winDiagnostics, QueueModifierActivation, _model.Settings.EnableModifierHotkey,
                    () => _hotkey?.Registration,
                    (registration, time, forwarded) => _hotkey?.ReportHookMatch(registration, time, forwarded),
                    QueueAltTab, QueueBackgroundClick);
            }
            else
            {
                _windowsKey.Refresh();
            }
            SyncBackgroundClickObserver();
            SortOrderButton.ToolTip = "Toggle custom/recent launch order (Windows key).";
        }
        catch (Exception ex)
        {
            _winDiagnostics?.Write($"UI hook error: {ex.GetType().Name}: {ex.Message}");
            _windowsKey?.Dispose();
            _windowsKey = null;
            SortOrderButton.ToolTip = "Windows key interception unavailable: " + ex.Message +
                " Click to toggle the order, or reactivate the launcher to retry.";
            throw;
        }
    }

    private void QueueModifierActivation()
    {
        // The hook thread must never synchronously wait for the UI thread.
        var hook = _windowsKey;
        if (hook is null) return;
        var generation = hook.ModifierGeneration;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed && !_exiting && ReferenceEquals(hook, _windowsKey) &&
                hook.ModifierEnabled && hook.ModifierGeneration == generation)
            {
                _winDiagnostics?.Write("UI modifier-only activation");
                ShowLauncher();
            }
        }));
    }

    private void QueueAltTab()
    {
        // The native hook has already identified the foreground main window.
        // Do not require IsActive here: Windows may have switched apps already.
        var generation = Volatile.Read(ref _visibilityGeneration);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (generation == Volatile.Read(ref _visibilityGeneration))
                TryHideOnAltTab();
        }));
    }

    internal bool TryHideOnAltTab()
    {
        if (!_model.Settings.HideOnAltTab || !IsVisible || _disposed || _exiting ||
            OwnedWindows.Cast<Window>().Any(window => window.IsVisible)) return false;
        HideLauncher();
        return true;
    }

    private void SyncBackgroundClickObserver()
    {
        try { _windowsKey?.SetBackgroundClickEnabled(IsVisible && _backgroundClickThrough && !_disposed && !_exiting); }
        catch (Exception ex)
        {
            _winDiagnostics?.Write("UI background click observer: " + ex.Message);
            System.Diagnostics.Trace.TraceWarning("Background click observer: " + ex.Message);
        }
    }

    private void QueueBackgroundClick()
    {
        // The native observer identifies the target before Windows transfers
        // focus. Let Windows deliver the original click, then hide on the UI
        // dispatcher without requiring the launcher to still be active.
        var visibility = Volatile.Read(ref _visibilityGeneration);
        var appearance = Volatile.Read(ref _backgroundClickGeneration);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (visibility == Volatile.Read(ref _visibilityGeneration) &&
                appearance == Volatile.Read(ref _backgroundClickGeneration))
                TryHideOnBackgroundClick();
        }));
    }

    internal bool TryHideOnBackgroundClick()
    {
        if (!_backgroundClickThrough || !IsVisible || _disposed || _exiting ||
            _dragging || IsBusy || Mouse.Captured is not null ||
            OwnedWindows.Cast<Window>().Any(window => window.IsVisible)) return false;
        HideLauncher();
        return true;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _winDiagnostics?.Write($"UI activated active={IsActive} visible={IsVisible} {_windowsKey?.WindowState}");
        // Retry registration when returning from another window, including
        // recovery after a failed startup or a silently removed native hook.
        // Smoke-test windows do not install global hooks unless requested.
        if (_tray is null && _windowsKey is null) return;
        try { EnsureWindowsKeyHook(); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Windows key: " + ex.Message);
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        _winDiagnostics?.Write($"UI deactivated active={IsActive} visible={IsVisible} {_windowsKey?.WindowState}");
        _windowsKey?.CancelGesture();
        base.OnDeactivated(e);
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

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Interlocked.Increment(ref _visibilityGeneration);
        SyncBackgroundClickObserver();
        _winDiagnostics?.Write($"UI visibility={IsVisible} active={IsActive} {_windowsKey?.WindowState}");
        if (!IsVisible)
        {
            PowerButton.ContextMenu.IsOpen = false;
            if (_loadingRecentFiles) _discardRecentFiles = true;
            CancelGitFetch();
            _model.FetchBeforeOpen = false;
            CancelFilterFocus();
            return;
        }
        _websiteFocusTrace?.Stop("launcher reopened");
        // Every newly shown launcher starts with an empty filter.
        _model.Filter = "";
        RequestFilterFocus();
        RefreshWebsiteIcons();
    }

    private void CancelFilterFocus()
    {
        _pendingFilterFocus?.Abort();
        _pendingFilterFocus = null;
    }

    private void RequestFilterFocus()
    {
        CancelFilterFocus();
        if (!IsVisible || _disposed || _exiting) return;
        // A tab click can assign focus to the tab after its selection changes.
        // Wait until binding/layout finish, before processing another input.
        _pendingFilterFocus = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _pendingFilterFocus = null;
            if (IsVisible && !_disposed && !_exiting && !IsBusy &&
                !OwnedWindows.Cast<Window>().Any(window => window.IsVisible))
                FocusFilter();
        }));
    }

    private void FocusFilter(bool selectAll = false)
    {
        if (_model.IsDailyNotesTab)
        {
            DailyNotes.FocusDay();
            return;
        }
        if (_model.IsProcessesTab)
        {
            ProcessPanel.FocusFilter(selectAll);
            return;
        }
        FilterBox.BringIntoView();
        FocusManager.SetFocusedElement(this, FilterBox);
        FilterBox.Focus();
        if (selectAll) FilterBox.SelectAll();
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedTab))
            RequestFilterFocus();

        if (e.PropertyName == nameof(MainViewModel.VisibleRows))
        {
            _dragCandidate = null;
            _lastClicked = null;
            _lastButton = null;
            ClearDropIndicator();
            RefreshWebsiteIcons();
        }
    }

    private void RefreshWebsiteIcons()
    {
        if (_favicons is null || _disposed || _exiting || !IsVisible || _model.Kind != ShortcutKind.Websites)
            return;

        foreach (var group in _model.VisibleRows
            .Where(row => row.Shortcut?.Kind == ShortcutKind.Websites)
            .Select(row => (Row: row, Origin: WebsiteFaviconService.Origin(row.Target)))
            .Where(item => item.Origin is not null)
            .GroupBy(item => item.Origin!.AbsoluteUri, StringComparer.Ordinal))
        {
            var task = _favicons.GetAsync(group.First().Origin!);
            if (task.IsCompletedSuccessfully)
            {
                foreach (var item in group) item.Row.WebsiteIcon = task.Result;
            }
            else if (_pendingFaviconOrigins.Add(group.Key))
                _ = ApplyWebsiteIconAsync(group.Key, task);
        }
    }

    private async System.Threading.Tasks.Task ApplyWebsiteIconAsync(string origin,
        System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource?> task)
    {
        System.Windows.Media.Imaging.BitmapSource? icon = null;
        try { icon = await task.ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Website icon: " + ex.GetType().Name); }

        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
            {
                _pendingFaviconOrigins.Remove(origin);
                if (_disposed || _exiting || !IsVisible || _model.Kind != ShortcutKind.Websites) return;
                // Filtering, editing, import and Recent order recreate rows.
                // Update only the current rows that still match this origin.
                foreach (var row in _model.VisibleRows)
                    if (row.Shortcut?.Kind == ShortcutKind.Websites &&
                        WebsiteFaviconService.Origin(row.Target)?.AbsoluteUri == origin)
                        row.WebsiteIcon = icon;
            }, DispatcherPriority.Background).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Website icon update: " + ex.GetType().Name); }
    }

    private void ObserveWinKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LWin or Key.RWin)
            _winDiagnostics?.Write($"WPF Win {key} {e.RoutedEvent.Name} handled={e.Handled} repeat={e.IsRepeat} active={IsActive} {_windowsKey?.WindowState}");
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_windowsKey?.IsCapturing == true)
        {
            e.Handled = true;
            return;
        }

        // A popup owns its navigation and Escape. Never dispatch a library
        // shortcut from a power-menu key event.
        if (PowerButton.ContextMenu.IsOpen) return;

        if (e.Key == Key.Escape)
        {
            if (_model.IsDailyNotesTab && DailyNotes.CloseOverlay()) { e.Handled = true; return; }
            e.Handled = true;
            if (!_dragging) HideLauncher();
            return;
        }

        if (IsBusy)
        {
            e.Handled = true;
            return;
        }

        var modifiers = Keyboard.Modifiers;
        // Alt combinations are reported as Key.System by WPF.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Enter normally opens a library shortcut even outside the filter.
        // When the power button has focus, Enter/Down open its menu instead.
        if (PowerButton.IsKeyboardFocusWithin && modifiers == ModifierKeys.None &&
            key is Key.Enter or Key.Down)
        {
            e.Handled = true;
            if (!e.IsRepeat) OpenPowerMenu();
            return;
        }

        if (_model.IsDailyNotesTab)
        {
            if (key == Key.F10 && modifiers == ModifierKeys.None)
            { if (!e.IsRepeat) ShowSettings(); e.Handled = true; }
            else if (TrySwitchTab(key, modifiers)) e.Handled = true;
            else if (key == Key.F3 && modifiers == ModifierKeys.None)
            { DailyNotes.OpenArchive(); e.Handled = true; }
            else if ((key == Key.Add && modifiers == ModifierKeys.Control) ||
                (key == Key.OemPlus && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift))))
            { if (!e.IsRepeat) DailyNotes.AddNote(); e.Handled = true; }
            else if (modifiers == ModifierKeys.Control && (key is Key.D0 or Key.NumPad0))
            { ResetZoom(); e.Handled = true; }
            return;
        }

        if (_model.IsProcessesTab)
        {
            if (key == Key.F10 && modifiers == ModifierKeys.None)
            { if (!e.IsRepeat) ShowSettings(); e.Handled = true; }
            else if (TrySwitchTab(key, modifiers) || TryFocusFilter(key, modifiers) ||
                ProcessPanel.TryHandleKey(key, modifiers, e.IsRepeat, Keyboard.FocusedElement is TextBoxBase))
                e.Handled = true;
            else if (modifiers == ModifierKeys.Control && (key is Key.D0 or Key.NumPad0))
            { ResetZoom(); e.Handled = true; }
            return;
        }

        if (TryNavigateShortcuts(key, modifiers, Keyboard.FocusedElement as DependencyObject))
        {
            e.Handled = true;
            return;
        }

        if (TryHandleRecentShortcut(key, modifiers, e.IsRepeat, Keyboard.FocusedElement as DependencyObject))
        {
            e.Handled = true;
            return;
        }

        if (TryHandleLaunchShortcut(key, modifiers, e.IsRepeat, Keyboard.FocusedElement as DependencyObject))
        {
            e.Handled = true;
            return;
        }

        if (TryHandleLibraryShortcut(key, modifiers, e.IsRepeat, Keyboard.FocusedElement is TextBoxBase))
        {
            e.Handled = true;
            return;
        }

        if (TrySelectMode(key, modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control && (key is Key.D0 or Key.NumPad0))
        {
            ResetZoom();
            e.Handled = true;
            return;
        }

        if (TryFocusFilter(key, modifiers))
        {
            e.Handled = true;
            return;
        }

        if (key == Key.F2 && modifiers == ModifierKeys.None && _model.HasSelection)
        {
            e.Handled = true;
            if (!e.IsRepeat) EditSelected();
            return;
        }

        if (TrySwitchTab(key, modifiers))
            e.Handled = true;
    }

    internal bool TrySwitchTab(Key key, ModifierKeys modifiers)
    {
        var count = Tabs.Items.Count;
        if (key == Key.Tab &&
            (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            if (count == 0) return false;
            var direction = modifiers == ModifierKeys.Control ? 1 : -1;
            // Keep the existing shared filter and focus behavior by using
            // the same SelectedTab setter as the numbered shortcuts.
            _model.SelectedTab = (_model.SelectedTab + count + direction) % count;
            return true;
        }

        if (modifiers != ModifierKeys.Control) return false;
        var tab = key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            Key.D5 or Key.NumPad5 => 4,
            Key.D6 or Key.NumPad6 => 5,
            _ => -1
        };
        if (tab < 0 || tab >= count) return false;
        _model.SelectedTab = tab;
        return true;
    }

    internal enum LibraryAction { AddShortcut, AddGroup, Delete, Copy, Earlier, Later, Settings }

    internal static LibraryAction? ResolveLibraryShortcut(Key key, ModifierKeys modifiers, bool textEditing)
    {
        if (key == Key.F10 && modifiers == ModifierKeys.None) return LibraryAction.Settings;
        if (key == Key.N)
        {
            if (modifiers == ModifierKeys.Control) return LibraryAction.AddShortcut;
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) return LibraryAction.AddGroup;
        }

        // Do not steal standard copy, delete or word navigation from a text
        // editor, even when a shortcut or group is currently selected.
        if (textEditing) return null;
        if (key == Key.Delete && modifiers == ModifierKeys.None) return LibraryAction.Delete;
        if (modifiers != ModifierKeys.Control) return null;
        return key switch
        {
            Key.C => LibraryAction.Copy,
            Key.Left => LibraryAction.Earlier,
            Key.Right => LibraryAction.Later,
            _ => null
        };
    }

    internal bool CanExecuteLibraryAction(LibraryAction action) => !_dragging &&
        (_model.IsLibraryTab || action == LibraryAction.Settings) && (action switch
    {
        LibraryAction.AddShortcut or LibraryAction.AddGroup or LibraryAction.Settings => true,
        LibraryAction.Delete => _model.HasSelection,
        LibraryAction.Copy => _model.HasShortcutSelection,
        LibraryAction.Earlier or LibraryAction.Later => _model.CanReorder,
        _ => false
    });

    internal bool TryHandleLibraryShortcut(Key key, ModifierKeys modifiers, bool isRepeat, bool textEditing)
    {
        if (ResolveLibraryShortcut(key, modifiers, textEditing) is not LibraryAction action) return false;
        // A held key must not open another dialog or repeat a destructive
        // action after that dialog closes.
        if (!isRepeat) ExecuteLibraryAction(action);
        return true;
    }

    private void ExecuteLibraryAction(LibraryAction action)
    {
        if (!CanExecuteLibraryAction(action)) return;
        switch (action)
        {
            case LibraryAction.Settings: ShowSettings(); break;
            case LibraryAction.AddShortcut: EditShortcut(null); break;
            case LibraryAction.AddGroup: EditGroup(null); break;
            case LibraryAction.Delete: DeleteSelected(); break;
            case LibraryAction.Copy:
                if (_model.SelectedEntry is Shortcut entry) EditShortcut(entry, copy: true);
                break;
            case LibraryAction.Earlier: TryOperation(() => _model.MoveSelected(-1)); break;
            case LibraryAction.Later: TryOperation(() => _model.MoveSelected(1)); break;
        }
    }

    internal bool TrySelectMode(Key key, ModifierKeys modifiers, bool isRepeat = false)
    {
        if (!_model.IsLibraryTab || modifiers != ModifierKeys.Alt) return false;
        var index = key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            Key.D5 or Key.NumPad5 => 4,
            Key.D6 or Key.NumPad6 => 5,
            Key.D7 or Key.NumPad7 => 6,
            Key.D8 or Key.NumPad8 => 7,
            Key.D9 or Key.NumPad9 => 8,
            _ => -1
        };
        var modes = LaunchModes.Available(_model.Kind);
        if (index < 0 || index >= modes.Count) return false;
        if (isRepeat || IsBusy) return true;
        var mode = modes[index];
        if (mode == LaunchMode.GitExtensions && _model.CurrentMode == mode)
            _model.FetchBeforeOpen = true;
        else
            _model.CurrentMode = mode;
        return true;
    }

    private void GitExtensionsRadio_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _model.Kind != ShortcutKind.Folders || IsBusy) return;
        _model.CurrentMode = LaunchMode.GitExtensions;
        _model.FetchBeforeOpen = true;
        e.Handled = true;
    }

    internal int ZoomPercent => _model.Settings.ZoomPercent;

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsBusy || TryZoomWheel(e.Delta, Keyboard.Modifiers))
            e.Handled = true;
    }

    internal bool TryZoomWheel(int delta, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control || delta == 0)
        {
            _zoomWheelRemainder = 0;
            return false;
        }

        // Preserve fractional detents from high-resolution mouse wheels.
        var total = (long)_zoomWheelRemainder + delta;
        var steps = total / 120;
        _zoomWheelRemainder = (int)(total % 120);
        var next = (int)Math.Clamp(ZoomPercent + steps * LauncherZoom.Step,
            LauncherZoom.Minimum, LauncherZoom.Maximum);
        if ((next == LauncherZoom.Maximum && delta > 0) ||
            (next == LauncherZoom.Minimum && delta < 0))
            _zoomWheelRemainder = 0;
        SetZoom(next);
        return true;
    }

    internal void ResetZoom()
    {
        _zoomWheelRemainder = 0;
        SetZoom(LauncherZoom.Default);
    }

    private void SetZoom(int percent)
    {
        if (percent == ZoomPercent) return;
        TryOperation(() =>
        {
            _model.SaveSettings(_model.Settings with { ZoomPercent = percent });
            ApplyZoom();
        });
    }

    private void ApplyZoom()
    {
        var scale = ZoomPercent / 100.0;
        RootLayout.LayoutTransform = new ScaleTransform(scale, scale);
        DailyNotes.ApplyZoom(ZoomPercent);
        FooterKeyboardHint.Text =
            $"Zoom: {ZoomPercent}%";

        // Modal editors use the same setting, including nested Start-menu pickers.
        void UpdateEditors(Window owner)
        {
            foreach (Window child in owner.OwnedWindows.Cast<Window>().ToArray())
            {
                if (child is EditorWindow editor) editor.ApplyZoom(ZoomPercent);
                UpdateEditors(child);
            }
        }
        UpdateEditors(this);
    }

    private void RootLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // At high zoom on smaller screens, let the toolbar scroll instead of
        // consuming the entire library viewport.
        if (TopControls is not null && e.NewSize.Height > 0)
            TopControls.MaxHeight = e.NewSize.Height * 0.55;
    }

    private void HeaderLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HeaderActions is null || HeaderBrand is null) return;
        var compact = e.NewSize.Width < 720;
        Grid.SetRow(HeaderActions, compact ? 1 : 0);
        Grid.SetColumn(HeaderActions, compact ? 0 : 1);
        Grid.SetColumnSpan(HeaderActions, compact ? 2 : 1);
        Grid.SetColumnSpan(HeaderBrand, compact ? 2 : 1);
        HeaderActions.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        HeaderActions.Margin = compact ? new Thickness(0, 5, 0, 0) : new Thickness(0);
    }

    private void SortOrder_Click(object sender, RoutedEventArgs e) => ToggleRecentOrder();

    internal void ToggleRecentOrder()
    {
        if (!_model.IsLibraryTab || _dragging || IsBusy || _disposed || _exiting) return;
        var focused = FocusManager.GetFocusedElement(this) as DependencyObject;
        var fromLibrary = ReferenceEquals(focused, LibraryList) ||
            (focused is not null && ItemsControl.ContainerFromElement(LibraryList, focused) is ListBoxItem);
        var fromFilter = ReferenceEquals(focused, FilterBox);
        CancelFilterFocus();
        _model.ToggleRecentOrder();
        _winDiagnostics?.Write($"UI order switched recent={_model.SortByRecent}");
        if (fromLibrary && _model.SelectedRow is TreeRowViewModel row) FocusLibraryRow(row);
        else if (fromLibrary || fromFilter) FocusFilter();
    }

    internal bool TryFocusFilter(Key key, ModifierKeys modifiers)
    {
        if (key != Key.F3 || modifiers != ModifierKeys.None) return false;
        FocusFilter(selectAll: true);
        return true;
    }

    internal bool TryNavigateShortcuts(Key key, ModifierKeys modifiers, DependencyObject? focusedElement)
    {
        if (!_model.IsLibraryTab || _dragging || IsBusy || modifiers != ModifierKeys.None ||
            key is not (Key.Up or Key.Down or Key.Left or Key.Right))
            return false;

        var fromFilter = ReferenceEquals(focusedElement, FilterBox);
        if (fromFilter && key != Key.Down) return false;

        var focusedItem = focusedElement is null ? null :
            ItemsControl.ContainerFromElement(LibraryList, focusedElement) as ListBoxItem;
        var focusedRow = focusedItem?.DataContext as TreeRowViewModel ??
            (ReferenceEquals(focusedElement, LibraryList) ? _model.SelectedRow : null);
        if (!fromFilter && focusedRow is { IsGroup: true } groupRow &&
            key is Key.Left or Key.Right)
        {
            // Search results always reveal matching descendants without
            // changing the group's saved expansion state.
            if (!_model.IsFiltering && groupRow.Expanded != (key == Key.Right))
            {
                _model.ToggleGroup(groupRow.Id);
                // Toggling rebuilds the row objects and containers. Restore
                // focus to the current header rather than the old container.
                var refreshed = _model.VisibleRows.FirstOrDefault(row => row.Id == groupRow.Id);
                if (refreshed is not null) FocusLibraryRow(refreshed);
            }
            return true;
        }

        // Leave vertical navigation from group headers to native WPF
        // navigation. Once on a shortcut, move only between visible cards.
        if (!fromFilter && !ReferenceEquals(focusedElement, LibraryList) &&
            focusedItem?.DataContext is not TreeRowViewModel { IsShortcut: true })
            return false;

        var shortcuts = _model.VisibleRows.Where(row => row.IsShortcut).ToArray();
        if (shortcuts.Length == 0) return true;

        var current = Array.FindIndex(shortcuts, row => row.Id == _model.SelectedRow?.Id);
        if (fromFilter || current < 0)
        {
            FocusLibraryRow(shortcuts[0]);
            return true;
        }

        // All visible rows are realized by the adaptive panel. Use actual
        // layout slots, so navigation follows resizing, nesting and zoom.
        LibraryList.UpdateLayout();
        var bounds = new Rect[shortcuts.Length];
        for (var index = 0; index < shortcuts.Length; index++)
            bounds[index] = LibraryList.ItemContainerGenerator.ContainerFromItem(shortcuts[index])
                is ListBoxItem item ? System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(item) : Rect.Empty;

        var next = AdaptiveLibraryPanel.FindAdjacentCard(bounds, current, key);
        if (next >= 0) FocusLibraryRow(shortcuts[next]);
        return true;
    }

    private void FocusLibraryRow(TreeRowViewModel row)
    {
        CancelFilterFocus();
        _lastClicked = null;
        _lastButton = null;
        _dragCandidate = null;
        _model.SelectedRow = row;
        LibraryList.ScrollIntoView(row);
        LibraryList.UpdateLayout();
        if (LibraryList.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item) return;
        item.BringIntoView();
        FocusManager.SetFocusedElement(this, item);
        item.Focus();
    }

    internal bool TryHandleRecentShortcut(Key key, ModifierKeys modifiers, bool isRepeat,
        DependencyObject? focusedElement = null)
    {
        if (!_model.IsLibraryTab || key != Key.Enter || modifiers != ModifierKeys.Alt || _model.Kind != ShortcutKind.Applications)
            return false;
        if (!isRepeat && _model.ResolveKeyboardTarget(ReferenceEquals(focusedElement, FilterBox)) is Shortcut entry)
            ShowRecentFiles(entry);
        return true;
    }

    private void ShowRecentFiles(Shortcut entry)
    {
        if (_dragging || IsBusy || _disposed || _exiting || !IsVisible) return;
        _lastClicked = null;
        _lastButton = null;
        _dragCandidate = null;
        _discardRecentFiles = false;
        CancelFilterFocus();
        SetRecentBusy(true);

        try
        {
            // Shell.Application and Jump List COM objects stay on a dedicated
            // STA thread. Only managed document data crosses back to the UI.
            var worker = new Thread(() =>
            {
                IReadOnlyList<RecentDocument> documents = Array.Empty<RecentDocument>();
                Exception? error = null;
                try { documents = _recentDocuments(entry); }
                catch (Exception ex) { error = ex; }

                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                        new Action(() => CompleteRecentFiles(entry, documents, error)));
            })
            {
                IsBackground = true,
                Name = "BadWolfLauncher Recent files"
            };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
        catch (Exception ex)
        {
            CompleteRecentFiles(entry, Array.Empty<RecentDocument>(), ex);
        }
    }

    private void SetRecentBusy(bool busy)
    {
        _loadingRecentFiles = busy;
        SetBusyOverlay(busy, "Loading recent files…");
    }

    private void SetBusyOverlay(bool busy, string message)
    {
        BusyMessage.Text = message;
        AutomationProperties.SetName(RecentBusyProgress, message);
        RecentBusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RecentBusyProgress.IsIndeterminate = busy;
    }

    private void CompleteRecentFiles(Shortcut entry, IReadOnlyList<RecentDocument> documents, Exception? error)
    {
        if (_disposed || _exiting) return;
        SetRecentBusy(false);
        // Esc or hiding the launcher invalidates the pending dialog, even if
        // the launcher was shown again before the native lookup completed.
        if (_discardRecentFiles || !IsVisible || _model.Kind != ShortcutKind.Applications)
        {
            if (IsVisible) RequestFilterFocus();
            return;
        }

        if (error is not null)
        {
            ShowError(error.Message);
            return;
        }

        if (documents.Count == 0) return;
        TryOperation(() =>
        {
            var dialog = new RecentFilesDialog(entry.Name, documents,
                (file, elevated) => LaunchAndRecord(entry, file.CreatePlan(elevated))) { Owner = this };
            if (dialog.ShowDialog() == true) HideLauncher();
        });
    }

    internal bool TryHandleLaunchShortcut(Key key, ModifierKeys modifiers, bool isRepeat,
        DependencyObject? focusedElement)
    {
        if (!_model.IsLibraryTab || key != Key.Enter || modifiers is not (ModifierKeys.None or ModifierKeys.Shift))
            return false;

        var fromFilter = ReferenceEquals(focusedElement, FilterBox);
        var entry = _model.ResolveKeyboardTarget(fromFilter);
        if (entry is null) return fromFilter;

        // A held Enter must not repeatedly launch a target, including after
        // a cancelled UAC prompt. Shift+Enter on a website is also consumed.
        if (!isRepeat && !_dragging && !IsBusy)
        {
            _lastClicked = null;
            _lastButton = null;
            _dragCandidate = null;
            ActivateShortcut(entry, modifiers == ModifierKeys.Shift, fromFilter);
        }
        return true;
    }

    private void ActivateShortcut(Shortcut entry, bool elevated, bool fromFilter = false)
    {
        // Keyboard and mouse share the exact same launch rules.
        if (elevated && entry.Kind == ShortcutKind.Websites) return;
        TryLaunch(entry, elevated, fromFilter);
    }

    private void Entry_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsBusy) { e.Handled = true; return; }
        if (sender is not ListBoxItem item || item.DataContext is not TreeRowViewModel row) return;
        // The expand/collapse button owns its own gesture.
        if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject, item) is not null)
        {
            _dragCandidate = null;
            _lastClicked = null;
            _lastButton = null;
            return;
        }

        var activate = e.ClickCount == 2 && _lastClicked == row.Id && _lastButton == e.ChangedButton;
        _lastClicked = row.Id;
        _lastButton = e.ChangedButton;
        item.IsSelected = true;
        item.Focus();
        e.Handled = true;

        _dragCandidate = !activate && e.ChangedButton == MouseButton.Left && _model.CanArrange ? row : null;
        _dragStart = e.GetPosition(this);
        if (!activate) return;

        _lastClicked = null;
        _lastButton = null;
        if (row.IsGroup)
        {
            if (e.ChangedButton == MouseButton.Left) _model.ToggleGroup(row.Id);
            return;
        }
        if (row.Shortcut is Shortcut entry)
            ActivateClickedShortcut(entry, e.ChangedButton, Keyboard.Modifiers);
    }

    internal void ActivateClickedShortcut(Shortcut entry, MouseButton button, ModifierKeys modifiers)
    {
        if (IsBusy) return;
        if (entry.Kind == ShortcutKind.Applications && button == MouseButton.Left &&
            modifiers == ModifierKeys.Alt)
        {
            ShowRecentFiles(entry);
            return;
        }

        ActivateShortcut(entry, button == MouseButton.Right);
    }

    private static T? FindAncestor<T>(DependencyObject? child, DependencyObject stop) where T : DependencyObject
    {
        while (child is not null && child != stop)
        {
            if (child is T result) return result;
            child = child is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(child)
                : LogicalTreeHelper.GetParent(child);
        }
        return null;
    }

    private void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _dragCandidate = null;

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging || _dragCandidate is not { } row) return;
        if (e.LeftButton != MouseButtonState.Pressed || !_model.CanArrange)
        {
            _dragCandidate = null;
            return;
        }
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragCandidate = null;
        _lastClicked = null;
        _lastButton = null;
        _dragging = true;
        _lastScroll = 0;
        try
        {
            var data = new DataObject(DragFormat, row.Id.ToString("D"));
            DragDrop.DoDragDrop(LibraryList, data, DragDropEffects.Move);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            _dragging = false;
            ClearDropIndicator();
            RootDropArea.Tag = null;
        }
        e.Handled = true;
    }

    private bool TryGetDrag(DragEventArgs e, out Guid id)
    {
        id = Guid.Empty;
        return _dragging && _model.CanArrange && e.Data.GetDataPresent(DragFormat) &&
            e.Data.GetData(DragFormat) is string text && Guid.TryParse(text, out id);
    }

    private static DropPlacement Placement(ListBoxItem item, TreeRowViewModel row, DragEventArgs e) =>
        GetDropPlacement(row.IsGroup, e.GetPosition(item), item.ActualWidth, item.ActualHeight);

    internal static DropPlacement GetDropPlacement(bool isGroup, Point point, double width, double height)
    {
        if (!isGroup) return point.X / Math.Max(1, width) < 0.5 ? DropPlacement.Before : DropPlacement.After;
        var fraction = point.Y / Math.Max(1, height);
        return fraction < 0.25 ? DropPlacement.Before :
            fraction > 0.75 ? DropPlacement.After : DropPlacement.Inside;
    }

    private void Row_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (sender is not ListBoxItem item || item.DataContext is not TreeRowViewModel row)
        {
            ClearDropIndicator();
            return;
        }
        AutoScroll(e);
        var placement = Placement(item, row, e);
        if (!TryGetDrag(e, out var id) || !_model.CanDrop(id, row.Id, placement))
        {
            ClearDropIndicator();
            return;
        }
        if (!ReferenceEquals(_dropIndicator, item)) ClearDropIndicator();
        _dropIndicator = item;
        item.Tag = placement.ToString();
        e.Effects = DragDropEffects.Move;
    }

    private void Row_DragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, _dropIndicator)) ClearDropIndicator();
    }

    private void Row_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        var placement = sender is ListBoxItem item && item.DataContext is TreeRowViewModel row
            ? Placement(item, row, e) : DropPlacement.Root;
        ClearDropIndicator();
        if (sender is not ListBoxItem target || target.DataContext is not TreeRowViewModel targetRow ||
            !TryGetDrag(e, out var id) || !_model.CanDrop(id, targetRow.Id, placement)) return;
        TryOperation(() => _model.Drop(id, targetRow.Id, placement));
        e.Effects = DragDropEffects.Move;
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        ClearDropIndicator();
        var allowed = TryGetDrag(e, out var id) && _model.CanDrop(id, null, DropPlacement.Root);
        RootDropArea.Tag = allowed ? "Inside" : null;
        e.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Root_DragLeave(object sender, DragEventArgs e) => RootDropArea.Tag = null;

    private void Root_Drop(object sender, DragEventArgs e)
    {
        RootDropArea.Tag = null;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!TryGetDrag(e, out var id) || !_model.CanDrop(id, null, DropPlacement.Root)) return;
        TryOperation(() => _model.Drop(id, null, DropPlacement.Root));
        e.Effects = DragDropEffects.Move;
    }

    private void ClearDropIndicator()
    {
        if (_dropIndicator is not null) _dropIndicator.Tag = null;
        _dropIndicator = null;
    }

    private void AutoScroll(DragEventArgs e)
    {
        var now = Environment.TickCount64;
        if (now - _lastScroll < 75) return;
        if (FindVisualChild<ScrollViewer>(LibraryList) is not ScrollViewer scroll) return;
        var y = e.GetPosition(LibraryList).Y;
        if (y < 32) { scroll.LineUp(); _lastScroll = now; }
        else if (y > LibraryList.ActualHeight - 32) { scroll.LineDown(); _lastScroll = now; }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result) return result;
            if (FindVisualChild<T>(child) is T nested) return nested;
        }
        return null;
    }

    private void ToggleGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TreeRowViewModel { IsGroup: true } row })
            _model.ToggleGroup(row.Id);
    }

    private void TryLaunch(Shortcut entry, bool elevated, bool fromFilter = false)
    {
        if (IsBusy) return;
        TryOperation(() =>
        {
            var plan = _planner.Create(entry, _model.ModeForLaunch(entry, fromFilter), elevated);
            if (entry.Kind == ShortcutKind.Websites)
                LaunchWebsite(entry, plan);
            else if (plan.GitRepositoryRoot is string repository && _model.ShouldFetchGit(entry, fromFilter))
                _ = FetchThenLaunchAsync(entry, plan, repository, fromFilter);
            else if (LaunchAndRecord(entry, plan))
                HideLauncher();
        });
    }

    private async Task FetchThenLaunchAsync(Shortcut entry, LaunchPlan plan, string repository, bool fromFilter)
    {
        if (IsBusy || _disposed || _exiting || !IsVisible) return;
        var cancellation = new CancellationTokenSource();
        _gitFetchCancellation = cancellation;
        var generation = _visibilityGeneration;
        CancelFilterFocus();
        SetBusyOverlay(true, "Fetching Git repository…");

        Exception? error = null;
        try
        {
            // Resolve and start Git off the dispatcher, and wait for its
            // exit before opening Git Extensions. Fetch is never elevated.
            await Task.Run(() => _fetchGit(repository, cancellation.Token), cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }

        // Do not depend on the caller's ambient synchronization context.
        // Busy state, validation and the subsequent launch all belong to
        // the WPF dispatcher, including when called by a test or adapter.
        try
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() =>
                CompleteGitFetch(entry, plan, fromFilter, generation, cancellation, error),
                DispatcherPriority.Normal).Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Git fetch completion: " + ex.GetType().Name);
        }
        finally { cancellation.Dispose(); }
    }

    private void CancelGitFetch()
    {
        // Shutdown can abort the dispatcher's pending completion after the
        // worker has already disposed its cancellation source.
        try { _gitFetchCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void CompleteGitFetch(Shortcut entry, LaunchPlan plan, bool fromFilter, int generation,
        CancellationTokenSource cancellation, Exception? error)
    {
        if (!ReferenceEquals(_gitFetchCancellation, cancellation)) return;
        var cancelled = cancellation.IsCancellationRequested;
        _gitFetchCancellation = null;
        if (_disposed || _exiting) return;
        SetBusyOverlay(false, "Fetching Git repository…");

        // A hide/reopen (including Esc or Alt+Tab) invalidates the launch.
        // Never open a stale repository or display a stale failure dialog.
        var target = _model.ResolveKeyboardTarget(fromFilter);
        if (cancelled || !IsVisible || generation != _visibilityGeneration ||
            target is null || target.Id != entry.Id || target.Target != entry.Target ||
            !_model.ShouldFetchGit(entry, fromFilter))
        {
            if (IsVisible) RequestFilterFocus();
            return;
        }

        if (error is not null)
        {
            ShowError(error.Message + "\n\nUncheck Fetch to open the repository without fetching.");
            RequestFilterFocus();
            return;
        }

        TryOperation(() =>
        {
            if (LaunchAndRecord(entry, plan)) HideLauncher();
        });
        if (IsVisible) RequestFilterFocus();
    }

    internal void LaunchWebsite(Shortcut entry, LaunchPlan plan)
    {
        // Keep the initiating window in the foreground until Shell accepts
        // the URL. Hiding it first can lose the right to activate a browser.
        // Transfer foreground before hiding or writing launch history.
        var generation = _visibilityGeneration;
        _websiteFocusTrace?.Stop("next website launch");
        CancelFilterFocus();
        Action? complete = null;
        FirefoxRemoteFocusRecovery? recovery = null;
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            complete = _websiteFocus?.Prepare(handle, plan.FileName, TraceWebsiteFocus, value => recovery = value);
        }
        catch (Exception ex) { TraceWebsiteFocus("WEB preparation failed: " + ex.GetType().Name); }

        var accepted = false;
        TraceWebsiteFocus($"UI website handoff begin visible={IsVisible} {_windowsKey?.WindowState}");
        _websiteFocusTrace?.Mark("before Shell");
        try { accepted = _launch(plan); }
        finally
        {
            TraceWebsiteFocus($"UI website Shell returned accepted={accepted} visible={IsVisible} {_windowsKey?.WindowState}");
            _websiteFocusTrace?.Mark("after Shell");
        }
        if (!accepted) return; // Filter, selection and focus remain unchanged.

        // Do not hide or activate anything on behalf of an earlier session
        // if the user explicitly hid/reopened the launcher during ShellExecute.
        if (generation == _visibilityGeneration && IsVisible && !_disposed && !_exiting)
        {
            try { complete?.Invoke(); }
            catch (Exception ex) { TraceWebsiteFocus("WEB activation failed: " + ex.GetType().Name); }
            _websiteFocusTrace?.Mark("after activation request");
            if (generation == _visibilityGeneration && IsVisible && !_disposed && !_exiting)
                HideLauncher();
            else
                recovery = null;
        }
        else recovery = null;
        TraceWebsiteFocus($"UI website handoff end visible={IsVisible} {_windowsKey?.WindowState}");
        _websiteFocusTrace?.Mark("after hide");
        RecordAcceptedLaunch(entry);
        _websiteFocusTrace?.Mark("after history write");
        if (!IsVisible && !_disposed && !_exiting)
            _websiteFocusTrace?.Start(recovery is null ? null : recovery.Observe);
    }

    private void TraceWebsiteFocus(string message) => _winDiagnostics?.Write(message);

    private bool LaunchAndRecord(Shortcut entry, LaunchPlan plan)
    {
        if (!_launch(plan)) return false;
        RecordAcceptedLaunch(entry);
        return true;
    }

    private void RecordAcceptedLaunch(Shortcut entry)
    {
        try { _model.RecordLaunch(entry.Id); }
        catch (Exception ex)
        {
            // Windows accepted the launch already. Never report it as failed
            // or encourage a second launch because history could not be saved.
            var message = "Windows accepted the launch, but the recent launch order could not be saved. " + ex.Message;
            if (_tray is not null)
                _tray.ShowBalloonTip(5000, "BadWolfLauncher", message, Forms.ToolTipIcon.Warning);
            else
                System.Diagnostics.Trace.TraceWarning(message);
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.AddShortcut);
    private void Edit_Click(object sender, RoutedEventArgs e) => EditSelected();

    private void EditSelected()
    {
        if (_model.SelectedEntry is Shortcut entry) EditShortcut(entry);
        else if (_model.SelectedRow?.Group is ShortcutGroup group) EditGroup(group);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.Copy);

    private void EditShortcut(Shortcut? entry, bool copy = false)
    {
        TryOperation(() =>
        {
            var dialog = new EntryEditor(_model.Kind, entry, _model.Groups, _model.SelectedParent, copy) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is Shortcut result)
                _model.SaveShortcut(result);
        });
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.Delete);

    private void DeleteSelected()
    {
        if (_model.SelectedEntry is Shortcut entry)
        {
            if (Confirm($"Remove the shortcut \"{entry.Name}\"?\nThe original target will not be deleted."))
                TryOperation(() => _model.RemoveShortcut(entry));
        }
        else if (_model.SelectedRow?.Group is ShortcutGroup group &&
            Confirm($"Remove group \"{group.Name}\"?\nIts direct children will be moved to the parent group (or root). Nested groups and shortcuts will be retained."))
            TryOperation(() => _model.RemoveGroup(group));
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.AddGroup);

    private void EditGroup(ShortcutGroup? group)
    {
        TryOperation(() =>
        {
            var dialog = new GroupEditor(_model.Kind, group, _model.Groups, _model.SelectedParent) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is ShortcutGroup result)
                _model.SaveGroup(result);
        });
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.Earlier);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.Later);

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        TryOperation(() =>
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export library and settings",
                Filter = "BadWolfLauncher archive (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = "BadWolfLauncher-backup.json",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true) return;
            _model.Export(dialog.FileName);
            MessageBox.Show(this, "All four tabs and settings have been exported.", "BadWolfLauncher",
                MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        TryOperation(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import library and settings",
                Filter = "BadWolfLauncher archive (*.json)|*.json",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;
            var incoming = ShortcutExchange.Import(dialog.FileName);
            var choice = MessageBox.Show(this,
                $"The archive contains {incoming.Data.Groups.Count} groups and {incoming.Data.Shortcuts.Count} shortcuts across all tabs.\n\n" +
                (incoming.Settings is not null
                    ? "Both import modes restore the archived settings. External application paths that are missing on this computer will be cleared.\n\n"
                    : "This older archive does not contain settings. Your current settings will be kept.\n\n") +
                "Yes: merge (keep your current library and add imported copies).\n" +
                "No: replace your entire library with the archive.\nCancel: make no changes.",
                "Import BadWolfLauncher library", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (choice == MessageBoxResult.Cancel) return;
            var replace = choice == MessageBoxResult.No;
            if (replace && !Confirm("Replace all existing groups and shortcuts in all four tabs?\nA backup will be created before importing."))
                return;
            var backup = _model.Import(incoming, replace, ApplySettings);
            MessageBox.Show(this, "Import completed.\nPrevious library and settings backup:\n" + backup, "BadWolfLauncher",
                MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e) => _model.Filter = "";
    private bool CanUsePowerMenu() => IsVisible && !_disposed && !_exiting && !_dragging &&
        !IsBusy && !OwnedWindows.Cast<Window>().Any(window => window.IsVisible);

    private void PowerButton_Click(object sender, RoutedEventArgs e) => OpenPowerMenu();

    private void PowerButton_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!CanUsePowerMenu()) { e.Handled = true; return; }
        CancelFilterFocus();
        PowerButton.ContextMenu.Placement = PlacementMode.Top;
        PowerButton.ContextMenu.PlacementTarget = PowerButton;
    }

    private void OpenPowerMenu()
    {
        if (!CanUsePowerMenu()) return;
        CancelFilterFocus();
        var menu = PowerButton.ContextMenu;
        menu.PlacementTarget = PowerButton;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    private async void PowerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } &&
            Enum.TryParse<SystemPowerAction>(tag, out var action) && Enum.IsDefined(action))
            await TryExecutePowerActionAsync(action);
    }

    internal async Task<bool> TryExecutePowerActionAsync(SystemPowerAction action)
    {
        if (!Enum.IsDefined(action) || !CanUsePowerMenu()) return false;
        PowerButton.ContextMenu.IsOpen = false;
        _powerActionPending = true;
        PowerButton.IsEnabled = false;
        var busyOverlay = false;
        var generation = _visibilityGeneration;
        var accepted = false;
        Exception? error = null;
        try
        {
            var confirmation = WindowsPowerActions.ConfirmationMessage(action);
            if (confirmation is not null && !_confirmPowerAction(confirmation)) return false;
            if (_disposed || _exiting || !IsVisible) return false;
            generation = _visibilityGeneration;
            CancelFilterFocus();
            SetBusyOverlay(true, WindowsPowerActions.DisplayName(action) + "…");
            busyOverlay = true;
            await _executePowerAction(action).ConfigureAwait(false);
            accepted = true;
        }
        catch (Exception ex) { error = ex; }
        finally
        {
            // Callers (including adapters and tests) need not have an
            // ambient WPF synchronization context. Complete all UI work
            // on the dispatcher even if the request finishes on a worker.
            if (Dispatcher.CheckAccess())
                CompletePowerAction(action, generation, busyOverlay, accepted, error);
            else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                try
                {
                    await Dispatcher.InvokeAsync(() =>
                        CompletePowerAction(action, generation, busyOverlay, accepted, error),
                        DispatcherPriority.Normal).Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
            }
        }
        return accepted;
    }

    private void CompletePowerAction(SystemPowerAction action, int generation, bool busyOverlay,
        bool accepted, Exception? error)
    {
        try
        {
            if (_disposed || _exiting) return;
            // Do not hide a different visibility session on a delayed result.
            if (accepted && generation == _visibilityGeneration)
                HideLauncher();
            else if (error is not null)
                ShowError(WindowsPowerActions.DisplayName(action) + " failed.\n\n" + error.Message);
        }
        finally
        {
            _powerActionPending = false;
            if (!_disposed && !_exiting)
            {
                if (busyOverlay) SetBusyOverlay(false, "");
                PowerButton.IsEnabled = true;
                if (IsVisible) RequestFilterFocus();
            }
        }
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => HideLauncher();
    private void Settings_Click(object sender, RoutedEventArgs e) => ExecuteLibraryAction(LibraryAction.Settings);

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        TryOperation(() =>
        {
            var theme = _model.Settings.Theme == LauncherTheme.Dark ? LauncherTheme.Light : LauncherTheme.Dark;
            _model.SaveSettings(_model.Settings with { Theme = theme });
            ApplyTheme();
        });
    }

    private void ApplyTheme()
    {
        ThemeManager.Apply(_model.Settings.Theme);
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        ThemeButton.Content = _model.Settings.Theme == LauncherTheme.Dark ? "☀ Light" : "☾ Dark";
    }

    internal void ApplyBackgroundTransparency(int percent, bool allowClickThrough)
    {
        if (!LauncherBackgroundTransparency.IsValid(percent))
            throw new ArgumentOutOfRangeException(nameof(percent));

        // Layered-window hit testing skips zero-alpha pixels. Never use
        // WS_EX_TRANSPARENT or Window.Opacity: those would also disable
        // interaction with the launcher controls. Keep one alpha level
        // unless the user explicitly opts in at maximum transparency.
        var clickThrough = LauncherBackgroundTransparency.AllowsClickThrough(percent, allowClickThrough);
        MainBackdrop.Opacity = clickThrough ? 0.0 : Math.Max(1.0 / 255.0, 1.0 - percent / 100.0);
        if (_backgroundClickThrough != clickThrough)
        {
            _backgroundClickThrough = clickThrough;
            Interlocked.Increment(ref _backgroundClickGeneration);
            SyncBackgroundClickObserver();
        }
    }

    internal SettingsEditor CreateSettingsEditor(Action<LauncherSettings> save)
    {
        var editor = new SettingsEditor(_model.Settings, save, ApplyBackgroundTransparency) { Owner = this };
        // Cancel, Escape, the title-bar close button and a failed save must
        // never leave an unsaved preview active after the dialog is closed.
        // On success the model already holds the newly saved setting.
        editor.Closed += (_, _) => ApplyBackgroundTransparency(_model.Settings.BackgroundTransparencyPercent,
            _model.Settings.AllowBackgroundClickThrough);
        return editor;
    }

    private void ShowSettings()
    {
        if (IsBusy || OwnedWindows.Cast<Window>().Any(x => x.IsVisible)) return;
        TryOperation(() => CreateSettingsEditor(ApplySettings).ShowDialog());
    }

    private void ApplySettings(LauncherSettings settings) =>
        ApplySettings(settings, () => _model.SaveSettings(settings));

    private void ApplySettings(LauncherSettings settings, Action persist)
    {
        var hotkey = _hotkey ?? throw new InvalidOperationException("Hotkey service is unavailable.");
        // A missing hook can be recovered here; changing unrelated settings
        // still works when the modifier-only shortcut is disabled.
        if (_windowsKey is null && settings.EnableModifierHotkey) EnsureWindowsKeyHook();
        var modifierHotkey = _windowsKey;
        var previous = hotkey.Active;
        var previousModifier = modifierHotkey?.ModifierEnabled ?? false;
        var previousStartup = _startup.ReadRegistration();
        hotkey.Register(settings.Hotkey);
        var startupApplied = false;
        var modifierApplied = false;
        try
        {
            if (modifierHotkey is not null)
            {
                modifierHotkey.SetModifierEnabled(settings.EnableModifierHotkey);
                modifierApplied = true;
            }
            _startup.SetEnabled(settings.StartWithWindows);
            startupApplied = true;
            persist();
        }
        catch (Exception saveError)
        {
            // A settings change is not committed until both the Windows
            // registration and persistence have succeeded.
            var restoreErrors = new System.Collections.Generic.List<Exception>();
            if (modifierApplied && modifierHotkey is not null)
            {
                try { modifierHotkey.SetModifierEnabled(previousModifier); }
                catch (Exception ex) { restoreErrors.Add(ex); }
            }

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
        ApplyTheme();
        ApplyBackgroundTransparency(_model.Settings.BackgroundTransparencyPercent, _model.Settings.AllowBackgroundClickThrough);
        _zoomWheelRemainder = 0;
        ApplyZoom();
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
        if (_showError is not null) { _showError(message); return; }
        if (IsVisible) MessageBox.Show(this, message, "BadWolfLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "BadWolfLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _favicons?.Dispose();
        DailyNotes.Dispose();
        ProcessPanel.Dispose();
        CancelGitFetch();
        _gitFetchCancellation = null;
        SetRecentBusy(false);
        CancelFilterFocus();
        IsVisibleChanged -= Window_IsVisibleChanged;
        _model.Error -= ShowError;
        _model.PropertyChanged -= Model_PropertyChanged;
        _windowsKey?.Dispose();
        _websiteFocusTrace?.Dispose();
        _winDiagnostics?.Write("END");
        _winDiagnostics?.Dispose();
        _hotkey?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _trayIcon?.Dispose();
        _menu?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}

