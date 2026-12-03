using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BadWolfLauncher.Core;
using BadWolfLauncher.Dialogs;
using BadWolfLauncher.Services;
using BadWolfLauncher.ViewModels;

namespace BadWolfLauncher.UiSmokeTests;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "BadWolfLauncher-ui-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Initialize XAML resources without starting the real application:
            // no global hotkey, tray icon or automatic-startup registration.
            var app = new App();
            app.InitializeComponent();
            var text = new TextBox { Style = (Style)app.FindResource(typeof(TextBox)), Text = "Selected text" };
            text.SelectAll();
            var foreground = ColorOf(text.Foreground);
            var background = ColorOf(text.Background);
            var selection = ColorOf(text.SelectionBrush);
            var selectionText = ColorOf(text.SelectionTextBrush);
            var opacity = text.SelectionOpacity;
            Check(text.SelectionLength == text.Text.Length, "Text selection is active");
            Check(opacity > 0 && opacity < 1, "Selection overlay is translucent");
            Check(Contrast(foreground, background) >= 4.5, "Input text contrast");
            Check(Contrast(selectionText, Blend(background, selection, opacity)) >= 4.5, "Selected glyph contrast");
            Check(Contrast(Blend(foreground, selection, opacity), Blend(background, selection, opacity)) >= 4.5,
                "Selection overlay does not obscure existing glyphs");

            var combo = new ComboBoxItem { Style = (Style)app.FindResource(typeof(ComboBoxItem)), Content = "Selected option", IsSelected = true };
            Check(Contrast(ColorOf(combo.Foreground), ColorOf(combo.Background)) >= 4.5, "Selected dropdown item contrast");

            var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "library.db")),
                new SettingsStore(Path.Combine(root, "settings.json")));
            using var window = new MainWindow(model);
            var list = (ListBox)window.FindName("LibraryList");
            var a = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Parent");
            var b = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Child", ParentId: a.Id);
            var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Example folder", "Description", root, b.Id);
            model.SaveGroup(a);
            model.SaveGroup(b);
            model.SaveShortcut(entry);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Check(list.Items.Count == 3 && model.VisibleRows.Select(x => x.Name).SequenceEqual(new[] { "Parent", "Child", "Example folder" }),
                "Nested tree XAML and bindings load");
            Check(model.SelectedEntry?.Id == entry.Id, "New shortcut is selected");
            model.ToggleGroup(a.Id);
            Check(model.VisibleRows.Count == 1, "Collapse hides descendants");
            model.Filter = "example";
            Check(model.VisibleRows.Count == 3 && model.VisibleRows[0].Expanded && model.IsFiltering,
                "Filter reveals matching descendants and their ancestors");
            model.Filter = "";
            Check(model.VisibleRows.Count == 1 && !model.VisibleRows[0].Expanded, "Clearing filter restores saved collapse state");
            model.ToggleGroup(a.Id);
            model.Drop(entry.Id, null, DropPlacement.Root);
            Check(model.VisibleRows.Last().Id == entry.Id && model.SelectedEntry?.GroupId is null, "Drop changes row order and preserves selection");
            var tc = entry with { GroupId = null, PreferredMode = LaunchMode.TotalCommander };
            model.SaveShortcut(tc);
            PumpBindings();
            Check(model.CurrentMode == LaunchMode.TotalCommander &&
                  ((RadioButton)window.FindName("FolderCommanderRadio")).IsChecked == true,
                  "Folder selection activates its saved toolbar radio");
            var ps = tc with { Id = Guid.NewGuid(), Name = "Other folder", PreferredMode = LaunchMode.PowerShell };
            model.SaveShortcut(ps);
            PumpBindings();
            Check(((RadioButton)window.FindName("FolderPowerShellRadio")).IsChecked == true,
                  "Selecting another folder switches the toolbar radio");
            list.SelectedItem = model.VisibleRows.Single(x => x.Id == tc.Id);
            PumpBindings();
            Check(model.CurrentMode == LaunchMode.TotalCommander &&
                  ((RadioButton)window.FindName("FolderCommanderRadio")).IsChecked == true,
                  "List selection restores the saved folder mode");
            var cmd = (RadioButton)window.FindName("FolderCmdRadio");
            cmd.SetCurrentValue(RadioButton.IsCheckedProperty, true);
            PumpBindings();
            Check(model.CurrentMode == LaunchMode.Cmd && model.ModeForLaunch(tc) == LaunchMode.Cmd &&
                  model.SelectedEntry?.PreferredMode == LaunchMode.TotalCommander,
                  "Toolbar override changes launch mode without editing the saved shortcut");
            list.SelectedItem = model.VisibleRows.Single(x => x.Id == ps.Id);
            list.SelectedItem = model.VisibleRows.Single(x => x.Id == tc.Id);
            PumpBindings();
            Check(model.CurrentMode == LaunchMode.TotalCommander, "Reselecting a shortcut restores its preference");
            var folderEditor = new EntryEditor(ShortcutKind.Folders, tc, model.Groups, copy: true);
            var editorRadios = LogicalDescendants(folderEditor).OfType<RadioButton>().ToArray();
            Check(editorRadios.Length == 4 && editorRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.TotalCommander,
                  "Copy editor preselects the original folder preference");
            folderEditor.Close();

            model.SelectedTab = 1;
            var filePath = Path.Combine(root, "source.txt");
            File.WriteAllText(filePath, "test");
            var file = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Source", "", filePath, null,
                PreferredMode: LaunchMode.NotepadPlusPlus);
            model.SaveShortcut(file);
            PumpBindings();
            Check(model.CurrentMode == LaunchMode.NotepadPlusPlus &&
                  ((RadioButton)window.FindName("FileNotepadRadio")).IsChecked == true,
                  "File selection activates its saved toolbar radio");
            model.SaveShortcut(file with { PreferredMode = LaunchMode.VisualStudio });
            PumpBindings();
            Check(((RadioButton)window.FindName("FileVisualStudioRadio")).IsChecked == true,
                  "Editing the saved file mode updates the toolbar");
            var fileEditor = new EntryEditor(ShortcutKind.Files, file, model.Groups);
            var fileRadios = LogicalDescendants(fileEditor).OfType<RadioButton>().ToArray();
            Check(fileRadios.Length == 4 && fileRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.NotepadPlusPlus,
                  "File editor shows all supported modes and its current preference");
            fileEditor.Close();

            var linkPath = Path.Combine(root, "Test application.lnk");
            var linkPlan = new LaunchPlan(linkPath, Array.Empty<string>(), null, true);
            var startInfo = WindowsLauncher.CreateStartInfo(linkPlan);
            Check(startInfo.UseShellExecute && startInfo.Verb == "runas" && startInfo.FileName == linkPath &&
                  string.IsNullOrEmpty(startInfo.WorkingDirectory), "Administrator request uses standard shell verb and original link");
            var policy = WindowsLauncher.DescribeLaunchError(linkPlan, new Win32Exception(1260));
            Check(policy.Contains("1260") && policy.Contains("AppLocker/CodeIntegrity") &&
                  policy.Contains("Administrator (runas)") && policy.Contains(linkPath),
                  "Policy denial identifies target, requested elevation and error code");
            Console.WriteLine("All BadWolfLauncher WPF smoke tests passed.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void PumpBindings() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject parent)
    {
        foreach (var item in LogicalTreeHelper.GetChildren(parent))
        {
            if (item is not DependencyObject child) continue;
            yield return child;
            foreach (var descendant in LogicalDescendants(child))
                yield return descendant;
        }
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static Color Blend(Color under, Color over, double opacity) => Color.FromRgb(
        (byte)Math.Round(under.R * (1 - opacity) + over.R * opacity),
        (byte)Math.Round(under.G * (1 - opacity) + over.G * opacity),
        (byte)Math.Round(under.B * (1 - opacity) + over.B * opacity));

    private static double Contrast(Color a, Color b)
    {
        var x = Luminance(a);
        var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    private static double Channel(byte component)
    {
        var value = component / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Test failed: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
