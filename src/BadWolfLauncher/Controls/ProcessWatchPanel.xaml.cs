using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BadWolfLauncher.Core;
using BadWolfLauncher.Dialogs;
using BadWolfLauncher.Services;
using BadWolfLauncher.ViewModels;

namespace BadWolfLauncher.Controls;

internal sealed class ProcessWatchRow : NotifyModel
{
    internal WatchedProcess Watch { get; private set; }
    internal IReadOnlyList<RunningProcess> Instances { get; private set; } = Array.Empty<RunningProcess>();
    internal ProcessWatchRow(WatchedProcess watch) => Watch = watch;
    public string Name => Watch.Name;
    public string ExecutablePath => Watch.ExecutablePath;
    public string Status => Instances.Count == 0 ? "Stopped / not detected" :
        Instances.Any(x => x.NotResponding) ? $"Not responding ({Instances.Count})" : $"Running ({Instances.Count})";
    public string Pids => Instances.Count == 0 ? "—" : string.Join(", ", Instances.Select(x => x.Pid));

    internal void Update(WatchedProcess watch, IReadOnlyList<RunningProcess> instances)
    {
        Watch = watch;
        Instances = instances;
        Changed(nameof(Name));
        Changed(nameof(ExecutablePath));
        Changed(nameof(Status));
        Changed(nameof(Pids));
    }
}

public partial class ProcessWatchPanel : UserControl, IDisposable
{
    private readonly ObservableCollection<ProcessWatchRow> _rows = new();
    private readonly DispatcherTimer _timer;
    private MainViewModel? _model;
    private IProcessWatchService? _service;
    private Func<string, bool>? _confirm;
    private Action<string>? _showError;
    private IReadOnlyList<RunningProcess> _snapshot = Array.Empty<RunningProcess>();
    private bool _refreshing;
    private bool _disposed;
    internal bool IsWorking { get; private set; }
    internal int WatchCount => _rows.Count;
    internal TextBox FilterInput => ProcessFilter;

    public ProcessWatchPanel()
    {
        InitializeComponent();
        ProcessList.ItemsSource = _rows;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        IsVisibleChanged += (_, _) =>
        {
            if (_disposed) return;
            if (IsVisible && _model is not null)
            {
                _timer.Start();
                RebuildRows();
                _ = RefreshAsync();
            }
            else _timer.Stop();
        };
    }

    internal void Configure(MainViewModel model, Func<string, bool> confirm, Action<string> showError,
        IProcessWatchService? service = null)
    {
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
        _model = model;
        _service = service ?? new WindowsProcessWatchService();
        _confirm = confirm;
        _showError = showError;
        _model.PropertyChanged += ModelChanged;
        RebuildRows();
        if (IsVisible) _timer.Start();
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Settings)) RebuildRows();
    }

    private static bool Matches(WatchedProcess watch, RunningProcess process) =>
        string.Equals(watch.ExecutablePath, process.ExecutablePath, StringComparison.OrdinalIgnoreCase);

    private void RebuildRows()
    {
        if (_disposed || _model is null) return;
        var query = ProcessFilter.Text.Trim();
        var desired = _model.Settings.WatchedProcesses.Where(x => query.Length == 0 ||
            x.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            x.ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var selected = (ProcessList.SelectedItem as ProcessWatchRow)?.ExecutablePath;
        if (!_rows.Select(x => x.ExecutablePath).SequenceEqual(desired.Select(x => x.ExecutablePath), StringComparer.OrdinalIgnoreCase))
        {
            _rows.Clear();
            foreach (var watch in desired) _rows.Add(new ProcessWatchRow(watch));
            ProcessList.SelectedItem = _rows.FirstOrDefault(x => string.Equals(x.ExecutablePath, selected, StringComparison.OrdinalIgnoreCase));
        }
        for (var i = 0; i < desired.Length; i++)
            _rows[i].Update(desired[i], _snapshot.Where(x => Matches(desired[i], x)).OrderBy(x => x.Pid).ToArray());
        EmptyMessage.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessSummary.Text = $"{_model.Settings.WatchedProcesses.Length} watched  •  {_rows.Count} visible  •  " +
            $"{_rows.Count(x => x.Instances.Count != 0)} running";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (AddProcessButton is null || CloseProcessButton is null || RestartProcessButton is null ||
            EditProcessButton is null || RemoveProcessButton is null || RefreshProcessButton is null || ProcessList is null) return;
        var selected = ProcessList.SelectedItem as ProcessWatchRow;
        AddProcessButton.IsEnabled = RefreshProcessButton.IsEnabled = !IsWorking;
        CloseProcessButton.IsEnabled = !IsWorking && selected is { Instances.Count: > 0 };
        RestartProcessButton.IsEnabled = EditProcessButton.IsEnabled = RemoveProcessButton.IsEnabled = !IsWorking && selected is not null;
    }

    internal async Task RefreshAsync()
    {
        if (_disposed || !IsVisible || _refreshing || IsWorking || _service is null ||
            _model?.Settings.WatchedProcesses.Length == 0) return;
        _refreshing = true;
        try
        {
            var snapshot = await Task.Run(_service.Read).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && !IsWorking) { _snapshot = snapshot; RebuildRows(); }
            });
        }
        catch (Exception ex)
        {
            if (!_disposed && !Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => ProcessSummary.Text = "Process refresh failed: " + ex.Message);
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => _refreshing = false);
        }
    }

    internal void FocusFilter(bool selectAll)
    {
        var owner = Window.GetWindow(this);
        if (owner is not null) FocusManager.SetFocusedElement(owner, ProcessFilter);
        ProcessFilter.Focus();
        if (selectAll) ProcessFilter.SelectAll();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => RebuildRows();
    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void Save(WatchedProcess[] watches) =>
        _model!.SaveSettings(_model.Settings with { WatchedProcesses = watches });

    private void SetWorking(bool value)
    {
        IsWorking = value;
        UpdateButtons();
    }

    private async Task AddAsync()
    {
        if (_disposed || IsWorking || _model is null || _service is null) return;
        SetWorking(true);
        try
        {
            var snapshot = await Task.Run(_service.Read).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (_disposed || !IsVisible) return;
                _snapshot = snapshot;
                var available = snapshot.Where(x => !_model.Settings.WatchedProcesses.Any(w => Matches(w, x))).ToArray();
                var picker = new RunningProcessPicker(available) { Owner = Window.GetWindow(this) };
                if (picker.ShowDialog() == true && picker.Result is WatchedProcess watch &&
                    !_model.Settings.WatchedProcesses.Any(x => string.Equals(x.ExecutablePath, watch.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                {
                    Save(_model.Settings.WatchedProcesses.Append(watch).ToArray());
                    ProcessFilter.Text = "";
                    RebuildRows();
                    ProcessList.SelectedItem = _rows.FirstOrDefault(x => string.Equals(x.ExecutablePath,
                        watch.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                }
            });
        }
        catch (Exception ex)
        {
            if (!_disposed && !Dispatcher.HasShutdownStarted) await Dispatcher.InvokeAsync(() => _showError?.Invoke(ex.Message));
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => { if (!_disposed) { SetWorking(false); RebuildRows(); } });
        }
    }

    private void EditSelected()
    {
        if (_disposed || IsWorking || _model is null || ProcessList.SelectedItem is not ProcessWatchRow row) return;
        try
        {
            var editor = new WatchedProcessEditor(row.Watch) { Owner = Window.GetWindow(this) };
            if (editor.ShowDialog() == true && editor.Result is WatchedProcess edited)
                Save(_model.Settings.WatchedProcesses.Select(x => string.Equals(x.ExecutablePath, edited.ExecutablePath,
                    StringComparison.OrdinalIgnoreCase) ? edited : x).ToArray());
        }
        catch (Exception ex) { _showError?.Invoke(ex.Message); }
    }

    internal void RemoveSelected()
    {
        if (_disposed || IsWorking || _model is null || ProcessList.SelectedItem is not ProcessWatchRow row) return;
        try
        {
            Save(_model.Settings.WatchedProcesses.Where(x => !string.Equals(x.ExecutablePath, row.ExecutablePath,
                StringComparison.OrdinalIgnoreCase)).ToArray());
        }
        catch (Exception ex) { _showError?.Invoke(ex.Message); }
    }

    internal async Task ExecuteAsync(bool restart)
    {
        if (_disposed || IsWorking || _service is null || ProcessList.SelectedItem is not ProcessWatchRow row) return;
        var watch = row.Watch;
        SetWorking(true);
        try
        {
            var snapshot = await Task.Run(_service.Read).ConfigureAwait(false);
            var targets = snapshot.Where(x => Matches(watch, x)).ToArray();
            var proceed = await Dispatcher.InvokeAsync(() =>
            {
                if (_disposed || !IsVisible) return false;
                _snapshot = snapshot;
                RebuildRows();
                if (targets.Length == 0 && !restart) return false;
                var action = restart ? (targets.Length == 0 ? "Start" : "Restart") : "Close";
                return _confirm?.Invoke($"{action} {watch.Name}?\n\n{watch.ExecutablePath}\n" +
                    $"{targets.Length} running instance(s) in your Windows session.\nSave open work before continuing.") == true;
            });
            if (!proceed) return;

            IReadOnlyList<RunningProcess> remaining = targets.Length == 0 ? Array.Empty<RunningProcess>() :
                await _service.CloseAsync(targets, force: false).ConfigureAwait(false);
            if (remaining.Count > 0)
            {
                var force = await Dispatcher.InvokeAsync(() => !_disposed && IsVisible &&
                    _confirm?.Invoke($"{remaining.Count} instance(s) of {watch.Name} did not close normally.\n\n" +
                        "Force close these confirmed instances? Unsaved data may be lost.") == true);
                if (!force) return;
                remaining = await _service.CloseAsync(remaining, force: true).ConfigureAwait(false);
                if (remaining.Count > 0) throw new InvalidOperationException("Windows could not close every confirmed process instance.");
            }
            if (restart && await Dispatcher.InvokeAsync(() => !_disposed))
            {
                var live = await Task.Run(_service.Read).ConfigureAwait(false);
                if (!live.Any(x => Matches(watch, x)))
                    await Task.Run(() => _service.Start(watch)).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (!_disposed && !Dispatcher.HasShutdownStarted) await Dispatcher.InvokeAsync(() => _showError?.Invoke(ex.Message));
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
                await Dispatcher.InvokeAsync(() => { if (!_disposed) { SetWorking(false); _ = RefreshAsync(); } });
        }
    }

    internal bool TryHandleKey(Key key, ModifierKeys modifiers, bool repeat, bool textEditing)
    {
        if (key == Key.Delete && modifiers == ModifierKeys.None && !textEditing)
        {
            if (!repeat) _ = ExecuteAsync(false);
            return true;
        }
        if (key == Key.N && modifiers == ModifierKeys.Control)
        {
            if (!repeat) _ = AddAsync();
            return true;
        }
        if (key == Key.F5 && modifiers == ModifierKeys.None)
        {
            if (!repeat) _ = RefreshAsync();
            return true;
        }
        if (key == Key.F2 && modifiers == ModifierKeys.None && !textEditing)
        {
            if (!repeat) EditSelected();
            return true;
        }
        return false;
    }

    private void Add_Click(object sender, RoutedEventArgs e) => _ = AddAsync();
    private void Close_Click(object sender, RoutedEventArgs e) => _ = ExecuteAsync(false);
    private void Restart_Click(object sender, RoutedEventArgs e) => _ = ExecuteAsync(true);
    private void Edit_Click(object sender, RoutedEventArgs e) => EditSelected();
    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
    }
}
