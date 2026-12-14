using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BadWolfLauncher.Core;
using BadWolfLauncher.Services;

namespace BadWolfLauncher.Dialogs;

internal sealed class RunningProcessPicker : EditorWindow
{
    public WatchedProcess? Result { get; private set; }

    internal RunningProcessPicker(IReadOnlyList<RunningProcess> processes) : base("Add running process", 760)
    {
        var filter = new TextBox();
        var list = new ListBox { DisplayMemberPath = nameof(RunningProcess.DisplayName), Height = 260 };
        list.SetResourceReference(Control.BackgroundProperty, "InputSurface");
        list.SetResourceReference(Control.ForegroundProperty, "Ink");
        list.SetResourceReference(Control.BorderBrushProperty, "CardBorder");
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var arguments = new TextBox();
        arguments.ToolTip = "Optional arguments used when starting or restarting. The original process command line is not captured.";
        AddField("Filter active processes by name, path or PID", filter);
        AddField("Running process", list);
        AddField("Selected executable", detail);
        AddField("Launch arguments (optional)", arguments);
        void Refresh()
        {
            var query = filter.Text.Trim();
            list.ItemsSource = processes.Where(x => x.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.SelectedIndex = list.Items.Count == 0 ? -1 : 0;
            detail.Text = (list.SelectedItem as RunningProcess)?.ExecutablePath ?? "No eligible running processes.";
        }
        list.SelectionChanged += (_, _) =>
            detail.Text = (list.SelectedItem as RunningProcess)?.ExecutablePath ?? "No eligible running processes.";
        filter.TextChanged += (_, _) => Refresh();
        Refresh();
        AddButtons(() =>
        {
            if (list.SelectedItem is not RunningProcess selected) throw new InvalidOperationException("Select a running process.");
            Result = new WatchedProcess(selected.ExecutablePath, selected.Name, arguments.Text);
        }, "Add");
        Loaded += (_, _) => filter.Focus();
    }
}

internal sealed class WatchedProcessEditor : EditorWindow
{
    public WatchedProcess? Result { get; private set; }
    internal WatchedProcessEditor(WatchedProcess watch) : base("Edit watched process")
    {
        var path = new TextBlock { Text = watch.ExecutablePath, TextWrapping = TextWrapping.Wrap };
        var name = new TextBox { Text = watch.Name };
        var arguments = new TextBox { Text = watch.Arguments };
        AddField("Executable", path);
        AddField("Name", name);
        AddField("Launch arguments (optional)", arguments);
        AddButtons(() =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("Enter a name.");
            Result = watch with { Name = name.Text.Trim(), Arguments = arguments.Text };
        });
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
    }
}
