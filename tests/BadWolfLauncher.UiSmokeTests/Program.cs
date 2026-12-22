using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BadWolfLauncher.Core;
using BadWolfLauncher.Controls;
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
            var app = new App(skipStartup: true);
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

            Check(Contrast(ColorOf((Brush)app.FindResource("Accent")), Colors.White) >= 4.5,
                  "Primary buttons and selected tabs have readable white text");
            Check(Contrast(ColorOf((Brush)app.FindResource("Ink")), ColorOf((Brush)app.FindResource("SelectedSurface"))) >= 4.5,
                  "Selected cards have readable names");
            Check(Contrast(ColorOf((Brush)app.FindResource("Muted")), ColorOf((Brush)app.FindResource("GroupSurface"))) >= 4.5,
                  "Group secondary text has sufficient contrast");
            CheckAdaptiveLayout();
            CheckThemes(app);

            var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "library.db")),
                new SettingsStore(Path.Combine(root, "settings.json")));
            using var window = new MainWindow(model);
            window.ShowActivated = false;
            window.Left = -10000;
            window.Top = -10000;
            window.Show();
            window.UpdateLayout();
            PumpBindings();
            var list = (ListBox)window.FindName("LibraryList");
            var a = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Parent");
            var b = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Child", ParentId: a.Id);
            var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Example folder", "Description", root, b.Id, Tags: "unique-tag");
            model.SaveGroup(a);
            model.SaveGroup(b);
            model.SaveShortcut(entry);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            window.UpdateLayout();
            PumpBindings();
            Console.WriteLine($"Nested tree: tab={model.SelectedTab}, items={list.Items.Count}, rows={string.Join(", ", model.VisibleRows.Select(x => x.Name))}");
            Check(list.Items.Count == 3 && model.VisibleRows.Select(x => x.Name).SequenceEqual(new[] { "Parent", "Child", "Example folder" }),
                "Nested tree XAML and bindings load");
            Check(model.SelectedEntry?.Id == entry.Id, "New shortcut is selected");
            Check(model.LibrarySummary == "1 visible shortcut  ·  2 groups" && model.VisibleRows.Last().Depth == 2,
                  "Library summary and nested card depth follow the visible tree");
            list.ApplyTemplate();
            list.Measure(new Size(1080, 550));
            list.Arrange(new Rect(0, 0, 1080, 550));
            list.UpdateLayout();
            Check(VisualDescendants(list).OfType<AdaptiveLibraryPanel>().Any(),
                  "Main window uses the adaptive card panel");
            Check(list.ItemContainerGenerator.ContainerFromItem(model.VisibleRows.Last()) is ListBoxItem,
                  "Card retains the existing selectable item container");
            model.ToggleGroup(a.Id);
            Check(model.VisibleRows.Count == 1, "Collapse hides descendants");
            model.Filter = "example";
            Check(model.VisibleRows.Count == 3 && model.VisibleRows[0].Expanded && model.IsFiltering,
                "Filter reveals matching descendants and their ancestors");
            model.Filter = "DESCRIPTION";
            Check(model.VisibleRows.Count == 3 && model.VisibleRows.Last().Id == entry.Id, "Description search reveals nested shortcuts");
            model.Filter = "UNIQUE-TAG";
            Check(model.VisibleRows.Count == 3 && model.VisibleRows.Last().Id == entry.Id, "Tag search reveals nested shortcuts");
            model.Filter = "example";
            PumpBindings();
            var filterBox = (TextBox)window.FindName("FilterBox");
            Check(window.TryFocusFilter(Key.F3, ModifierKeys.None) &&
                  filterBox.SelectionLength == filterBox.Text.Length && filterBox.Text == "example",
                  "F3 selects existing name filter text without clearing it");
            Check(!window.TryFocusFilter(Key.F3, ModifierKeys.Control) && !window.TryFocusFilter(Key.F2, ModifierKeys.None),
                  "Only unmodified F3 activates the filter");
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
            var folderModes = LaunchModes.Available(ShortcutKind.Folders);
            var folderRadioNames = new[] { "FolderExplorerRadio", "FolderCommanderRadio", "FolderCmdRadio", "FolderPowerShellRadio", "FolderGitExtensionsRadio" };
            for (var index = 0; index < folderModes.Count; index++)
            {
                Check(window.TrySelectMode((Key)((int)Key.D1 + index), ModifierKeys.Alt), "Alt+number selects a folder opening mode");
                PumpBindings();
                Check(model.CurrentMode == folderModes[index] &&
                      ((RadioButton)window.FindName(folderRadioNames[index])).IsChecked == true,
                      "Alt+number updates the corresponding folder radio");
            }
            Check(window.TrySelectMode(Key.NumPad2, ModifierKeys.Alt) && model.CurrentMode == LaunchMode.TotalCommander,
                  "Alt+numpad selects the corresponding opening mode");
            Check(!window.TrySelectMode(Key.D6, ModifierKeys.Alt) &&
                  !window.TrySelectMode(Key.D1, ModifierKeys.None) &&
                  !window.TrySelectMode(Key.D1, ModifierKeys.Control) &&
                  !window.TrySelectMode(Key.D1, ModifierKeys.Alt | ModifierKeys.Shift) &&
                  model.SelectedEntry?.PreferredMode == LaunchMode.TotalCommander,
                  "Unavailable or modified mode shortcuts do not change the stored preference");
            var folderEditor = new EntryEditor(ShortcutKind.Folders, tc, model.Groups, copy: true);
            var editorRadios = LogicalDescendants(folderEditor).OfType<RadioButton>().ToArray();
            Check(editorRadios.Length == 5 && editorRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.TotalCommander,
                  "Copy editor preselects the original folder preference");
            Check(editorRadios.Any(x => x.Tag is LaunchMode.GitExtensions), "Folder editor includes Git Extensions");
            folderEditor.Close();
            var gitEntry = tc with { PreferredMode = LaunchMode.GitExtensions };
            model.SaveShortcut(gitEntry);
            PumpBindings();
            Check(((RadioButton)window.FindName("FolderGitExtensionsRadio")).IsChecked == true,
                  "Git Extensions preference selects its toolbar radio");

            model.SelectedTab = 1;
            var filePath = Path.Combine(root, "source.txt");
            File.WriteAllText(filePath, "test");
            var file = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Source", "", filePath, null,
                PreferredMode: LaunchMode.NotepadPlusPlus);
            model.SaveShortcut(file);
            PumpBindings();
            var fileModes = LaunchModes.Available(ShortcutKind.Files);
            var fileRadioNames = new[] { "FileDefaultRadio", "FileNotepadRadio", "FileFirefoxRadio", "FileVisualStudioRadio" };
            for (var index = 0; index < fileModes.Count; index++)
            {
                Check(window.TrySelectMode((Key)((int)Key.D1 + index), ModifierKeys.Alt), "Alt+number selects a file opening mode");
                PumpBindings();
                Check(model.CurrentMode == fileModes[index] &&
                      ((RadioButton)window.FindName(fileRadioNames[index])).IsChecked == true,
                      "Alt+number updates the corresponding file radio");
            }
            Check(!window.TrySelectMode(Key.D5, ModifierKeys.Alt), "Alt+5 is unused for files");
            Check(window.TrySelectMode(Key.D2, ModifierKeys.Alt), "Restore file mode for existing tests");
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
            var editTarget = LogicalDescendants(fileEditor).OfType<TextBox>().Single(x => x.Text == filePath);
            editTarget.Text = Path.Combine(root, "page.html");
            Check(fileRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.NotepadPlusPlus,
                "Editing an existing file retains the saved mode when its target changes");
            fileEditor.Close();

            Check(WindowsLauncher.ClassifyAssociatedExecutable(@"C:\Program Files\Notepad++\NOTEPAD++.EXE") == LaunchMode.NotepadPlusPlus,
                "Notepad++ executable association is recognized");
            Check(WindowsLauncher.ClassifyAssociatedExecutable("\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\"") == LaunchMode.Firefox,
                "Quoted Firefox executable association is recognized");
            Check(WindowsLauncher.ClassifyAssociatedExecutable(@"C:\VS\Common7\IDE\devenv.exe") == LaunchMode.VisualStudio &&
                  WindowsLauncher.ClassifyAssociatedExecutable(@"C:\VS\VSLauncher.exe") == LaunchMode.VisualStudio,
                "Visual Studio and its version selector are recognized");
            Check(WindowsLauncher.ClassifyAssociatedExecutable("WINWORD.EXE") == LaunchMode.Default &&
                  WindowsLauncher.ClassifyAssociatedExecutable(null) == LaunchMode.Default,
                "Unsupported or missing association keeps Default");
            Check(WindowsLauncher.DetectFileLaunchMode(Path.Combine(root, "unknown.bw" + Guid.NewGuid().ToString("N"))) == LaunchMode.Default,
                "Windows association query handles unregistered extensions");

            var queried = new List<string>();
            var newEditor = new EntryEditor(ShortcutKind.Files, null, model.Groups, detectFileMode: path =>
            {
                queried.Add(path);
                return Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".txt" => LaunchMode.NotepadPlusPlus,
                    ".html" => LaunchMode.Firefox,
                    ".sln" => LaunchMode.VisualStudio,
                    _ => LaunchMode.Default
                };
            });
            var newRadios = LogicalDescendants(newEditor).OfType<RadioButton>().ToArray();
            var editorTextBoxes = LogicalDescendants(newEditor).OfType<TextBox>().ToArray();
            var targetBox = editorTextBoxes.Single(x => x.Name == "TargetBox");
            var nameBox = editorTextBoxes.Single(x => x.Name == "NameBox");
            Check(Array.IndexOf(editorTextBoxes, targetBox) < Array.IndexOf(editorTextBoxes, nameBox),
                  "Target path precedes the name field");
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.Default, "New file editor starts with Default");
            targetBox.Text = filePath;
            Check(nameBox.Text == "source", "New file editor suggests the filename without extension");
            targetBox.Text = Path.Combine(root, "example.report.txt");
            Check(nameBox.Text == "example.report", "Changing a target refreshes the automatically suggested name");
            targetBox.Text = filePath;
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.NotepadPlusPlus &&
                  queried.Last() == filePath, "Setting a new file target automatically selects its associated editor");
            newRadios.Single(x => x.Tag is LaunchMode mode && mode == LaunchMode.Default).IsChecked = true;
            nameBox.Text = "Manual choice";
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.Default,
                "Manual mode choice survives unrelated field edits");
            targetBox.Text = Path.Combine(root, "page.html");
            Check(nameBox.Text == "Manual choice", "Changing the target preserves a manually chosen name");
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.Firefox, "A new target refreshes the automatic selection");
            targetBox.Text = Path.Combine(root, "project.sln");
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.VisualStudio, "Visual Studio association updates radio");
            targetBox.Text = Path.Combine(root, "document.docx");
            Check(newRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.Default, "An unsupported associated app selects Default");
            newEditor.Close();

            var copyEditor = new EntryEditor(ShortcutKind.Files, file, model.Groups, copy: true,
                detectFileMode: _ => throw new Exception("Copy must not query associations"));
            var copyRadios = LogicalDescendants(copyEditor).OfType<RadioButton>().ToArray();
            LogicalDescendants(copyEditor).OfType<TextBox>().Single(x => x.Text == filePath).Text = Path.Combine(root, "other.html");
            Check(copyRadios.Single(x => x.IsChecked == true).Tag is LaunchMode.NotepadPlusPlus,
                "Copy editor preserves the source preference");
            copyEditor.Close();

            var linkPath = Path.Combine(root, "Test application.lnk");
            var linkPlan = new LaunchPlan(linkPath, Array.Empty<string>(), null, true);
            var startInfo = WindowsLauncher.CreateStartInfo(linkPlan);
            Check(startInfo.UseShellExecute && startInfo.Verb == "runas" && startInfo.FileName == linkPath &&
                  string.IsNullOrEmpty(startInfo.WorkingDirectory), "Administrator request uses standard shell verb and original link");
            var policy = WindowsLauncher.DescribeLaunchError(linkPlan, new Win32Exception(1260));
            Check(policy.Contains("1260") && policy.Contains("AppLocker/CodeIntegrity") &&
                  policy.Contains("Administrator (runas)") && policy.Contains(linkPath),
                  "Policy denial identifies target, requested elevation and error code");
            var userPrograms = Path.Combine(root, "User programs");
            var commonPrograms = Path.Combine(root, "Common programs");
            var toolsFolder = Path.Combine(userPrograms, "Tools");
            Directory.CreateDirectory(toolsFolder);
            Directory.CreateDirectory(commonPrograms);
            var userShortcut = Path.Combine(toolsFolder, "Example.lnk");
            var commonShortcut = Path.Combine(commonPrograms, "Example.lnk");
            File.WriteAllText(userShortcut, "");
            File.WriteAllText(commonShortcut, "");
            File.WriteAllText(Path.Combine(toolsFolder, "Ignore.txt"), "");
            var catalog = StartMenuCatalog.Read(new[]
            {
                (userPrograms, "Current user"), (commonPrograms, "All users"),
                (userPrograms, "Duplicate root"), (Path.Combine(root, "Missing"), "Missing")
            });
            Check(catalog.Count == 2, "Start menu catalog discovers only distinct classic shortcuts");
            Check(catalog.Any(x => x.FilePath == userShortcut && x.Name == "Example" &&
                  x.DisplayName.Contains("Tools") && x.DisplayName.Contains("Current user")),
                  "Catalog preserves nested paths and current-user scope");
            Check(catalog.Any(x => x.FilePath == commonShortcut && x.DisplayName.Contains("All users")),
                  "Catalog includes all-users shortcuts");
            var picker = new StartMenuPicker(catalog);
            var catalogFilter = LogicalDescendants(picker).OfType<TextBox>().Single();
            var catalogChoices = LogicalDescendants(picker).OfType<ComboBox>().Single();
            catalogFilter.Text = "Tools";
            Check(catalogChoices.Items.Count == 1 &&
                  catalogChoices.SelectedItem is StartMenuShortcut chosen && chosen.FilePath == userShortcut,
                  "Start menu picker filters original shortcuts");
            catalogFilter.Text = "No matching item";
            Check(catalogChoices.Items.Count == 0 && picker.Result is null, "Catalog does not create or launch a shortcut while browsing");
            picker.Close();
            var applicationEditor = new EntryEditor(ShortcutKind.Applications, null, Array.Empty<ShortcutGroup>());
            Check(LogicalDescendants(applicationEditor).OfType<Button>().Any(x => Equals(x.Content, "Choose from Start menu…")),
                  "Application editor exposes the Start menu shortcut picker");
            var appTarget = LogicalDescendants(applicationEditor).OfType<TextBox>().Single(x => x.Name == "TargetBox");
            var appName = LogicalDescendants(applicationEditor).OfType<TextBox>().Single(x => x.Name == "NameBox");
            var appArguments = LogicalDescendants(applicationEditor).OfType<TextBox>().Single(x => x.Name == "ArgumentsBox");
            appTarget.Text = userShortcut;
            Check(appName.Text == "Example", "Start menu target suggests the name without .lnk");
            var exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            appTarget.Text = exe;
            Check(appName.Text == "notepad" && appArguments.Text == "", "Application editor suggests an extensionless name and has an empty arguments field");
            applicationEditor.Close();

            const string arguments = "--profile \"Work profile\" --mode test";
            var appEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "My application", "", exe, null, LaunchArguments: arguments);
            var appCopy = new EntryEditor(ShortcutKind.Applications, appEntry, Array.Empty<ShortcutGroup>(), copy: true);
            Check(LogicalDescendants(appCopy).OfType<TextBox>().Single(x => x.Name == "ArgumentsBox").Text == arguments,
                  "Copy editor retains application arguments");
            appCopy.Close();
            var appStart = WindowsLauncher.CreateStartInfo(new LaunchPlan(exe, Array.Empty<string>(), Path.GetDirectoryName(exe), true, arguments));
            Check(appStart.UseShellExecute && appStart.Verb == "runas" && appStart.Arguments == arguments &&
                  appStart.ArgumentList.Count == 0, "Application arguments pass verbatim to the unchanged Windows Shell launch");
            Check(EntryEditor.SuggestName(ShortcutKind.Folders, Path.Combine(root, "folder.v1")) == "folder.v1",
                  "Folder names keep their dots");

            // Create a trusted temporary shortcut for icon extraction only. Do not execute it.
            var realLink = Path.Combine(root, "Icon test.lnk");
            var customIcon = Path.Combine(root, "Custom application icon.ico");
            using (var stream = File.Create(customIcon))
                System.Drawing.SystemIcons.Information.Save(stream);
            var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
            object shell = Activator.CreateInstance(shellType)!;
            object? linkObject = null;
            try
            {
                linkObject = ((dynamic)shell).CreateShortcut(realLink);
                ((dynamic)linkObject).TargetPath = exe;
                ((dynamic)linkObject).IconLocation = customIcon + ",0";
                ((dynamic)linkObject).Save();
            }
            finally
            {
                if (linkObject is not null) Marshal.FinalReleaseComObject(linkObject);
                Marshal.FinalReleaseComObject(shell);
            }
            var iconEntry = appEntry with { Target = realLink, LaunchArguments = null };
            Check(ShortcutIconConverter.GetIconLookup(iconEntry) == (realLink, true) &&
                  ShortcutIconConverter.GetIconLookup(appEntry) == (exe, true),
                  "Real local application shortcuts and executables use their distinct paths for icon lookup");
            Check(ShortcutIconConverter.ReadIcon(realLink, false, true) is ImageSource,
                  "Windows Shell extracts an icon from the real .lnk");
            var converter = new ShortcutIconConverter();
            var displayedIcon = converter.Convert(iconEntry, typeof(ImageSource), null!, CultureInfo.InvariantCulture)
                as System.Windows.Media.Imaging.BitmapSource;
            var expectedIcon = ShortcutIconConverter.ReadBaseIcon(customIcon) as System.Windows.Media.Imaging.BitmapSource;
            Check(displayedIcon is not null && expectedIcon is not null,
                  "Application shortcut converter displays a real icon");
            Check(SameIconPixels(displayedIcon!, expectedIcon!),
                  "Shortcut displays its custom base icon without the arrow overlay");
            Check(File.Exists(realLink), "Icon extraction retains the original Windows shortcut");
            Check(converter.Convert(iconEntry with { Target = Path.Combine(root, "Missing shortcut.lnk") },
                  typeof(ImageSource), null!, CultureInfo.InvariantCulture) is ImageSource,
                  "Missing shortcut has a fallback icon");
            const int ctrl = 0xA2, alt = 0xA4, win = 0x5B, f9 = 0x78, o = 0x4F, shift = 0xA0;
            var chord = new ModifierChord();
            bool Press(int key) => chord.Update(key, true);
            bool Release(int key) => chord.Update(key, false);

            Check(!Press(ctrl) && !Press(alt) && !Press(win) && !Press(win),
                  "Holding Ctrl+Alt+Win does not activate or repeat");
            Check(!Release(win) && !Release(alt) && Release(ctrl),
                  "Pure Ctrl+Alt+Win activates only on the last modifier release");
            Check(!Release(ctrl), "Duplicate key-up does not reopen the launcher");

            Check(!Press(win) && !Press(ctrl) && !Press(alt) &&
                  !Release(ctrl) && !Release(win) && Release(alt),
                  "Any modifier press and release order works");
            Check(!Press(ctrl) && !Press(alt) && !Release(alt) && !Release(ctrl),
                  "Incomplete chord does not activate");

            foreach (var extra in new[] { f9, o, shift })
            {
                Check(!Press(ctrl) && !Press(alt) && !Press(win) &&
                      !Press(extra) && !Release(extra) &&
                      !Release(ctrl) && !Release(alt) && !Release(win),
                      $"Extra key 0x{extra:X} cancels the chord even when released first");
            }
            Check(!Press(ctrl) && !Press(f9) && !Release(f9) && !Press(alt) && !Press(win) &&
                  !Release(win) && !Release(alt) && !Release(ctrl),
                  "An extra key pressed before completing the chord cancels it");
            Check(!Press(o) && !Press(ctrl) && !Press(alt) && !Press(win) &&
                  !Release(win) && !Release(alt) && !Release(ctrl) && !Release(o),
                  "An already-held extra key cancels the chord");
            Check(!Press(ctrl) && !Press(alt) && !Press(win) && !Release(win) &&
                  !Press(o) && !Release(o) && !Release(alt) && !Release(ctrl),
                  "An extra key after partial modifier release still cancels");
            Check(!Press(ctrl) && !Press(alt) && !Press(win) && !Press(f9) && !Press(f9) &&
                  !Release(win) && !Release(alt) && !Release(ctrl) && !Release(f9),
                  "Extra-key repeats and release order do not trigger the launcher");
            Check(!Press(ctrl) && !Press(alt) && !Press(win) &&
                  !Release(ctrl) && !Release(alt) && Release(win),
                  "A clean gesture works immediately after a cancelled gesture");
            Check(!Press(0xA3) && !Press(0xA5) && !Press(0x5C) &&
                  !Release(0x5C) && !Release(0xA5) && Release(0xA3),
                  "Right-hand modifiers support the pure chord");
            Check(!Press(ctrl) && !Press(0xA3) && !Press(alt) && !Press(win) &&
                  !Release(ctrl) && !Release(win) && !Release(alt) && Release(0xA3),
                  "Both physical Ctrl keys must be released before activation");
            chord.Reset(new[] { ctrl, alt, win });
            Check(!Release(win) && !Release(ctrl) && !Release(alt),
                  "Enabling during a held chord does not activate on release");
            Check(!Press(ctrl) && !Press(alt) && !Press(win), "A new gesture can be tracked");
            chord.Cancel();
            Check(!Release(ctrl) && !Release(alt) && !Release(win),
                  "Uncertain keyboard input cancels a pending gesture");
            Check(!Press(ctrl) && !Press(alt) && !Press(win) &&
                  !Release(ctrl) && !Release(alt) && Release(win),
                  "A cancellation without a key-up does not poison future gestures");

            Check(WindowsKeyHook.NormalizeKey(0x11, 0x1D, 0) == ctrl &&
                  WindowsKeyHook.NormalizeKey(0x11, 0x1D, 1) == 0xA3 &&
                  WindowsKeyHook.NormalizeKey(0x12, 0x38, 0) == alt &&
                  WindowsKeyHook.NormalizeKey(0x12, 0x38, 1) == 0xA5,
                  "Low-level hook normalizes left and right Ctrl/Alt independently");
            Check(WindowsKeyHook.NormalizeKey(0x10, 0x36, 0) == 0xA1 &&
                  WindowsKeyHook.NormalizeKey(0x13, 0x45, 0) == 0x13 &&
                  WindowsKeyHook.NormalizeKey(f9, 0x43, 0) == f9,
                  "Low-level hook preserves cancellation keys and Pause");

            using (var inputWindow = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("BadWolfLauncher shared hook smoke test")
                { Width = 1, Height = 1, WindowStyle = 0 }))
            using (var modifierMonitor = new WindowsKeyHook(inputWindow.Handle, () => { }))
            {
                modifierMonitor.SetModifierEnabled(true);
                Check(modifierMonitor.ModifierEnabled, "Shared hook can enable modifier-only shortcut");
                modifierMonitor.SetModifierEnabled(false);
                Check(!modifierMonitor.ModifierEnabled, "Shared hook disables modifier shortcut independently");
                modifierMonitor.SetModifierEnabled(true);
                Check(modifierMonitor.ModifierEnabled, "Shared hook can re-enable modifier-only shortcut");
            }

            CheckHotkeyPunctuation(root);
            CheckBranding(window);
            CheckShortcutLabels(window);
            CheckLibraryShortcuts(window, model, root);
            CheckZoom(window, model, root);
            CheckBackgroundTransparency(root);
            CheckPowerMenu(root);
            CheckShortcutNotes(root);
            CheckProcessWatchPanel(root);
            CheckDailyNotesPanel(root);
            CheckFilterAndKeyboardLaunch(root);
            CheckFilterOpenWith(root);
            CheckGitFetch(root);
            CheckGitFetchProcess(root);
            CheckFilterRecentShortcut(root);
            CheckWebsiteIconContrast(root);
            CheckWebsiteFavicons(root);
            CheckWebsiteFocusPolicy();
            CheckFirefoxRemoteFocusRecovery();
            CheckWebsiteFocusTrace();
            CheckWebsiteFocusHandoff(root);
            CheckArrowNavigation(root);
            CheckRecentOrder(root);
            CheckAltTabAndTags(root);
            CheckConfiguredWinHotkey();
            CheckWindowsKeyGesture(root);
            CheckWindowsKeyDiagnostics(root);
            CheckRecentFiles(root);
            CheckLibraryAndSettingsImport(root);
            var settingsEditor = new SettingsEditor(new LauncherSettings { EnableModifierHotkey = false, ZoomPercent = 130 }, _ => { });
            Check(LogicalDescendants(settingsEditor).OfType<CheckBox>().Any(x =>
                Equals(x.Content, "Also open with Ctrl+Alt+Win") && x.IsChecked == false),
                "Settings editor exposes the additional modifier hotkey toggle");
            var zoomChoice = LogicalDescendants(settingsEditor).OfType<ComboBox>().Single(x => x.Name == "ZoomChoice");
            Check(zoomChoice.Items.Count == 11 && Equals(zoomChoice.SelectedValue, 130), "Settings shows the stored interface scale and all supported values");
            settingsEditor.ApplyZoom(140);
            Check(Equals(zoomChoice.SelectedValue, 140), "An open settings editor stays synchronized with wheel zoom");
            Check(Math.Abs(((FrameworkElement)settingsEditor.Content).LayoutTransform.Value.M11 - 1.4) < 0.0001,
                  "Settings dialog contents scale together");
            settingsEditor.Close();
            CheckRenderedLibrary(root);
            Check(WindowsLauncher.DisplayName(LaunchMode.GitExtensions) == "Git Extensions", "Git Extensions has a readable label");
            var configuredGitExtensions = new LauncherSettings();
            configuredGitExtensions.ProgramPaths[LaunchMode.GitExtensions] = exe;
            Check(new WindowsLauncher(() => configuredGitExtensions).Resolve(LaunchMode.GitExtensions) == exe,
                  "Configured Git Extensions executable is resolved");
            Console.WriteLine("All BadWolfLauncher WPF smoke tests passed.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CheckAltTabAndTags(string root)
    {
        var gesture = new AltTabGesture();
        Check(!gesture.Update(true, false, false, false, true, false), "Plain Tab does not hide the launcher");
        Check(!gesture.Update(true, true, false, false, true, false), "A repeated Tab does not start a new gesture");
        Check(!gesture.Update(false, true, false, false, true, false), "Tab release does not hide");
        Check(gesture.Update(true, true, false, false, true, false), "Foreground Alt+Tab notifies the main window");
        Check(!gesture.Update(true, true, false, false, true, false), "Held Alt+Tab notifies only once");
        gesture.Update(false, false, false, false, false, false);
        Check(!gesture.Update(true, true, false, false, false, false), "Alt+Tab in another app does not hide the launcher");
        gesture.Reset(false);
        Check(!gesture.Update(true, true, true, false, true, false), "Ctrl+Alt+Tab is not intercepted");
        gesture.Reset(false);
        Check(!gesture.Update(true, true, false, true, true, false), "Win chords are not Alt+Tab");
        gesture.Reset(false);
        Check(!gesture.Update(true, true, false, false, true, true), "A suppressed Win chord does not notify Alt+Tab");
        gesture.Reset(true);
        Check(!gesture.Update(true, true, false, false, true, false), "Hook refresh while Tab is held does not duplicate notification");

        var store = new SettingsStore(Path.Combine(root, "alt-tab-settings.json"));
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "alt-tab.db")), store);
        using var window = new MainWindow(model) { ShowActivated = false, Left = -10000, Top = -10000 };
        window.Show();
        Check(!window.TryHideOnAltTab() && window.IsVisible, "Disabled Alt+Tab option leaves the main window visible");
        model.SaveSettings(model.Settings with { HideOnAltTab = true });
        Check(window.TryHideOnAltTab() && !window.IsVisible, "Enabled Alt+Tab option hides the main window without closing the app");
        Check(!window.TryHideOnAltTab(), "Alt+Tab does nothing when already hidden");
        window.Show();
        var owned = new Window { Owner = window, ShowActivated = false, Left = -10000, Top = -10000 };
        owned.Show();
        try { Check(!window.TryHideOnAltTab() && window.IsVisible && owned.IsVisible, "Alt+Tab does not dismiss an open editor"); }
        finally { owned.Close(); }
        window.Hide();

        var editor = new SettingsEditor(model.Settings, store.Save) { ShowActivated = false, Left = -10000, Top = -10000 };
        var checkbox = LogicalDescendants(editor).OfType<CheckBox>().Single(x => x.Name == "HideOnAltTabCheckBox");
        Check(checkbox.IsChecked == true, "Settings editor shows the current Alt+Tab preference");
        checkbox.IsChecked = false;
        var save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && !store.Load().HideOnAltTab, "Settings editor persists the changed Alt+Tab preference");

        foreach (var kind in Enum.GetValues<ShortcutKind>())
        {
            var target = kind switch
            {
                ShortcutKind.Folders => root,
                ShortcutKind.Websites => "https://example.com",
                ShortcutKind.Applications => Path.Combine(root, "app.exe"),
                _ => Path.Combine(root, "test.txt")
            };
            var entry = new Shortcut(Guid.NewGuid(), kind, "Tags example", "Description", target, null, Tags: "old, keyword");
            var add = new EntryEditor(kind, null, Array.Empty<ShortcutGroup>());
            Check(LogicalDescendants(add).OfType<TextBox>().Single(x => x.Name == "TagsBox").Text == "",
                $"New {kind} shortcut exposes an empty tags field");
            add.Close();
            var copy = new EntryEditor(kind, entry, Array.Empty<ShortcutGroup>(), copy: true);
            Check(LogicalDescendants(copy).OfType<TextBox>().Single(x => x.Name == "TagsBox").Text == entry.Tags,
                $"Copy {kind} shortcut preserves tags");
            copy.Close();
            var edit = new EntryEditor(kind, entry, Array.Empty<ShortcutGroup>()) { ShowActivated = false, Left = -10000, Top = -10000 };
            var tags = LogicalDescendants(edit).OfType<TextBox>().Single(x => x.Name == "TagsBox");
            Check(tags.Text == entry.Tags, $"Edit {kind} shortcut loads saved tags");
            tags.Text = "  new, updated  ";
            var saveEntry = LogicalDescendants(edit).OfType<Button>().Single(x => Equals(x.Content, "Save"));
            edit.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                saveEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
            Check(edit.ShowDialog() == true && edit.Result?.Id == entry.Id && edit.Result.Tags == "new, updated",
                $"Edit {kind} shortcut saves trimmed tags with the same identity");
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void CheckThemes(App app)
    {
        ThemeManager.Apply(LauncherTheme.Light);
        var text = new TextBox { Style = (Style)app.FindResource(typeof(TextBox)), Text = "Theme test" };
        var combo = new ComboBoxItem { Style = (Style)app.FindResource(typeof(ComboBoxItem)), Content = "Selected", IsSelected = true };
        var button = new Button { Style = (Style)app.FindResource("PrimaryButton"), Content = "Save" };
        var panel = new StackPanel();
        panel.Children.Add(text);
        panel.Children.Add(combo);
        panel.Children.Add(button);
        var host = new Window
        {
            Width = 320, Height = 210, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowActivated = false,
            ShowInTaskbar = false, Content = panel
        };
        host.Show();
        host.UpdateLayout();
        PumpBindings();
        var lightBackground = ColorOf(text.Background);
        Check(lightBackground == Colors.White, "Light theme starts with the expected input surface");

        try
        {
            foreach (var theme in new[] { LauncherTheme.Dark, LauncherTheme.Light })
            {
                ThemeManager.Apply(theme);
                PumpBindings();
                host.UpdateLayout();
                var bg = ColorOf(text.Background);
                var fg = ColorOf(text.Foreground);
                var expected = theme == LauncherTheme.Dark ? Color.FromRgb(28, 39, 57) : Colors.White;
                Console.WriteLine($"Theme {theme}: control={bg}, application={ColorOf((Brush)app.FindResource("InputSurface"))}, window={ColorOf((Brush)host.FindResource("InputSurface"))}, light={lightBackground}");
                Check(bg == expected && (theme == LauncherTheme.Dark) == (bg != lightBackground), "Existing controls update when switching " + theme);
                Check(Contrast(fg, bg) >= 4.5 && Contrast(ColorOf(text.CaretBrush), bg) >= 4.5, theme + " input and caret contrast");
                Check(Contrast(fg, Blend(bg, ColorOf(text.SelectionBrush), text.SelectionOpacity)) >= 4.5 &&
                      Contrast(Blend(fg, ColorOf(text.SelectionBrush), text.SelectionOpacity),
                          Blend(bg, ColorOf(text.SelectionBrush), text.SelectionOpacity)) >= 4.5, theme + " selection contrast");
                Check(Contrast(ColorOf(combo.Foreground), ColorOf(combo.Background)) >= 4.5, theme + " dropdown selection contrast");
                Check(Contrast(ColorOf(button.Foreground), ColorOf(button.Background)) >= 4.5, theme + " primary action contrast");
                Check(Contrast(ColorOf((Brush)app.FindResource("Muted")), ColorOf((Brush)app.FindResource("GroupSurface"))) >= 4.5,
                      theme + " secondary text contrast");
                text.IsEnabled = false;
                Check(Contrast(ColorOf(text.Foreground), ColorOf(text.Background)) >= 4.5, theme + " disabled input contrast");
                text.IsEnabled = true;
            }
        }
        finally { host.Close(); }
    }

    private static void CheckLibraryAndSettingsImport(string root)
    {
        var directory = Path.Combine(root, "import-settings");
        Directory.CreateDirectory(directory);
        var store = new ShortcutStore(Path.Combine(directory, "library.db"));
        var settingsStore = new SettingsStore(Path.Combine(directory, "settings.json"));
        var backupDirectory = Path.Combine(directory, "backups");
        var original = new LauncherSettings { Theme = LauncherTheme.Dark, ZoomPercent = 100, StartWithWindows = false };
        original.ProgramPaths[LaunchMode.Firefox] = Path.Combine(directory, "local.exe");
        File.WriteAllText(original.ProgramPaths[LaunchMode.Firefox], "");
        settingsStore.Save(original);
        var model = new MainViewModel(store, settingsStore, backupDirectory);
        var existing = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Local folder", "", directory, null);
        model.SaveShortcut(existing);
        var exportPath = Path.Combine(directory, "export.json");
        model.Export(exportPath);
        Check(ShortcutExchange.Import(exportPath).Settings?.ProgramPaths[LaunchMode.Firefox] ==
              original.ProgramPaths[LaunchMode.Firefox], "The launcher exports its actual current settings");

        var importedSettings = new LauncherSettings
        {
            Theme = LauncherTheme.Light, ZoomPercent = 130, StartWithWindows = false,
            EnableModifierHotkey = false, Hotkey = new HotkeySettings { Key = "F8" }
        };
        importedSettings.ProgramPaths[LaunchMode.Firefox] = Path.Combine(directory, "missing.exe");
        importedSettings.ProgramPaths[LaunchMode.GitExtensions] = original.ProgramPaths[LaunchMode.Firefox];
        var remote = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Imported folder", "", root, null);
        var incomingPath = Path.Combine(directory, "incoming.json");
        ShortcutExchange.Export(incomingPath, LauncherState.Empty.SaveShortcut(remote), importedSettings);
        var incoming = ShortcutExchange.Import(incomingPath);

        var applied = 0;
        // Exercise the real persistence callback without touching the actual
        // Windows global hotkeys or startup registration during UI smoke tests.
        void Apply(LauncherSettings selected, Action persist)
        {
            Check(selected.Theme == importedSettings.Theme, "Imported settings are passed to the live registration path");
            applied++;
            persist();
        }

        var backup = model.Import(incoming, false, Apply);
        var before = ShortcutExchange.Import(backup);
        Check(before.Data.Shortcuts.Single().Id == existing.Id &&
              before.Settings is { ZoomPercent: 100 } previousSettings &&
              previousSettings.ProgramPaths[LaunchMode.Firefox] == original.ProgramPaths[LaunchMode.Firefox],
              "The pre-import backup includes the previous library and settings");
        Check(store.Load().Shortcuts.Count == 2 && applied == 1 &&
              model.Settings.Theme == LauncherTheme.Light && settingsStore.Load().ZoomPercent == 130 &&
              !model.Settings.ProgramPaths.ContainsKey(LaunchMode.Firefox) &&
              settingsStore.Load().ProgramPaths[LaunchMode.GitExtensions] == original.ProgramPaths[LaunchMode.Firefox],
              "Merge keeps existing shortcuts and applies sanitized archived settings");

        var editor = new SettingsEditor(model.Settings, _ => { });
        try
        {
            var boxes = LogicalDescendants(editor).OfType<TextBox>().Select(x => x.Text).ToArray();
            Check(boxes.Length == 5 && boxes.Count(x => x == "") == 4 &&
                  boxes.Contains(original.ProgramPaths[LaunchMode.Firefox]),
                  "Missing external applications are blank in the actual Settings editor");
        }
        finally { editor.Close(); }

        model.Import(incoming, true, Apply);
        Check(store.Load().Shortcuts.Single().Id == remote.Id && applied == 2 &&
              settingsStore.Load().Hotkey == importedSettings.Hotkey,
              "Replace restores the library and settings");

        var legacy = incoming with { Version = 2, Settings = null };
        model.Import(legacy, true, (_, _) => throw new InvalidOperationException("Legacy settings must not be applied"));
        Check(applied == 2 && model.Settings.ZoomPercent == 130 && settingsStore.Load().Theme == LauncherTheme.Light,
              "Legacy archives keep the current settings");

        var rejected = incoming with { Data = LauncherState.Empty };
        try
        {
            model.Import(rejected, true, (_, _) => throw new InvalidOperationException("Hotkey conflict"));
            throw new Exception("Expected import registration failure");
        }
        catch (InvalidOperationException ex) when (ex.Message == "Hotkey conflict") { }
        Check(store.Load().Shortcuts.Single().Id == remote.Id && settingsStore.Load().ZoomPercent == 130,
              "A failed settings registration leaves the existing library and settings untouched");

        // Simulate a database write failure after settings have been saved:
        // temporarily hold a directory in place of the database file.
        var databasePath = Path.Combine(directory, "library.db");
        var savedDatabasePath = databasePath + ".saved";
        File.Move(databasePath, savedDatabasePath);
        Directory.CreateDirectory(databasePath);
        try
        {
            var replacement = incoming with { Settings = original, Data = LauncherState.Empty };
            var failed = false;
            try { model.Import(replacement, true, (_, persist) => persist()); }
            catch (Microsoft.Data.Sqlite.SqliteException) { failed = true; }
            Check(failed && settingsStore.Load().ZoomPercent == 130 &&
                  model.Settings.Theme == LauncherTheme.Light,
                  "A failed library write restores the previous settings");
        }
        finally
        {
            Directory.Delete(databasePath);
            File.Move(savedDatabasePath, databasePath);
        }
        Check(store.Load().Shortcuts.Single().Id == remote.Id,
              "The original database survives a failed import");
    }

    private static void CheckRecentFiles(string root)
    {
        var executable = Path.Combine(root, "recent example.exe");
        var firstPath = Path.Combine(root, "Recent first.txt");
        var secondPath = Path.Combine(root, "Recent second.txt");
        File.WriteAllText(executable, "Fixture; never executed.");
        File.WriteAllText(firstPath, "");
        File.WriteAllText(secondPath, "");
        var documents = RecentDocuments.BuildDocuments(executable, "--profile \"Work profile\"", root,
            new[] { firstPath, firstPath, secondPath, executable, root, "relative.txt" });
        Check(documents.Select(x => x.Path).SequenceEqual(new[] { firstPath, secondPath }),
              "Recent files preserve order, deduplicate paths, and exclude applications and folders");
        var normal = documents[0].CreatePlan(false);
        var elevated = documents[1].CreatePlan(true);
        Check(normal.FileName == executable && normal.Arguments.SequenceEqual(new[] { "--profile", "Work profile", firstPath }) &&
              normal.WorkingDirectory == root && !normal.Elevated && normal.RawArguments is null,
              "Recent file launches in the selected executable with separately quoted arguments");
        Check(elevated.Elevated && elevated.Arguments.Last() == secondPath &&
              WindowsLauncher.CreateStartInfo(elevated).Verb == "runas",
              "Recent administrator launch uses the existing Windows Shell runas verb");
        Check(RecentDocuments.ReadRecentPaths("BadWolfLauncher.Test." + Guid.NewGuid().ToString("N"), executable).Count == 0,
              "Native Recent API returns no documents for a nonexistent application ID");
        Check(RecentDocuments.Read(new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Folder", "", root, null)).Count == 0,
              "Recent provider is limited to applications");

        var launches = new List<LaunchPlan>();
        var reads = 0;
        var available = false;
        var uiThread = Environment.CurrentManagedThreadId;
        var workerThread = 0;
        var apartment = ApartmentState.Unknown;
        string? queriedTarget = null;
        using var releaseRead = new ManualResetEventSlim(true);
        using var readStarted = new ManualResetEventSlim(false);
        var recentStore = new ShortcutStore(Path.Combine(root, "recent-files.db"));
        var model = new MainViewModel(recentStore,
            new SettingsStore(Path.Combine(root, "recent-files-settings.json")));
        using var window = new MainWindow(model, plan => { launches.Add(plan); return true; }, entry =>
        {
            Interlocked.Increment(ref reads);
            workerThread = Environment.CurrentManagedThreadId;
            apartment = Thread.CurrentThread.GetApartmentState();
            queriedTarget = entry.Target;
            readStarted.Set();
            if (!releaseRead.Wait(TimeSpan.FromSeconds(15))) return Array.Empty<RecentDocument>();
            return available ? documents : Array.Empty<RecentDocument>();
        });
        window.ShowActivated = false;
        window.Left = -10000;
        window.Top = -10000;
        window.Show();
        Check(!window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false) && reads == 0,
              "Alt+Enter is inactive outside Applications");
        model.SelectedTab = 3;
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false) && reads == 0,
              "Alt+Enter without a selected application does nothing");
        var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Recent example", "", executable, null);
        model.SaveShortcut(entry);
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, true) && reads == 0,
              "Held Alt+Enter does not query or open another dialog");
        var overlay = (Grid)window.FindName("RecentBusyOverlay");
        var progress = (ProgressBar)window.FindName("RecentBusyProgress");
        Check(overlay.Visibility == Visibility.Collapsed && !progress.IsIndeterminate,
              "The busy indicator starts hidden");

        // A deliberately slow lookup must leave the dispatcher responsive.
        releaseRead.Reset();
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false) &&
              window.IsLoadingRecentFiles && overlay.Visibility == Visibility.Visible && progress.IsIndeterminate,
              "Alt+Enter shows the animated busy indicator immediately");
        PumpUntil(() => readStarted.IsSet);
        Check(queriedTarget == executable && workerThread != uiThread && apartment == ApartmentState.STA,
              "The selected application is queried on a separate STA thread");
        Check(window.IsLoadingRecentFiles && overlay.IsVisible && progress.IsIndeterminate,
              "The indicator stays visible while the dispatcher processes events");
        window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false);
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.Alt);
        window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, null);
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.None);
        Check(Volatile.Read(ref reads) == 1 && launches.Count == 0,
              "Additional Recent and launch requests are ignored while busy");
        releaseRead.Set();
        PumpUntil(() => !window.IsLoadingRecentFiles);
        Check(reads == 1 && launches.Count == 0 && window.OwnedWindows.Count == 0 && window.IsVisible &&
              overlay.Visibility == Visibility.Collapsed && !progress.IsIndeterminate,
              "An empty Recent list hides the indicator without opening a dialog or launching anything");
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.Alt);
        PumpUntil(() => !window.IsLoadingRecentFiles);
        Check(reads == 2 && launches.Count == 0 && window.OwnedWindows.Count == 0 && window.IsVisible &&
              overlay.Visibility == Visibility.Collapsed,
              "Alt+double left-click with no recent files does not fall back to launching the application");

        var attempts = new List<(RecentDocument Document, bool Elevated)>();
        var dialog = new RecentFilesDialog("Example", documents, (file, runAs) => { attempts.Add((file, runAs)); return false; });
        var list = LogicalDescendants(dialog).OfType<ListBox>().Single(x => x.Name == "RecentFiles");
        Check(list.Items.Count == 2 && ReferenceEquals(list.SelectedItem, documents[0]), "Recent dialog selects its first document");
        Check(dialog.TryHandleKey(Key.Enter, ModifierKeys.None, false) &&
              attempts.Count == 1 && attempts[0] == (documents[0], false), "Enter opens the selected recent file normally");
        list.SelectedIndex = 1;
        Check(dialog.TryHandleKey(Key.Enter, ModifierKeys.Shift, false) &&
              attempts.Count == 2 && attempts[1] == (documents[1], true), "Shift+Enter requests elevation for the selected recent file");
        Check(dialog.TryHandleKey(Key.Enter, ModifierKeys.Shift, true) &&
              !dialog.TryHandleKey(Key.Enter, ModifierKeys.Alt, false) && attempts.Count == 2,
              "Recent dialog ignores repeated Enter and other modifier combinations");
        list.SelectedIndex = -1;
        Check(dialog.TryHandleKey(Key.Enter, ModifierKeys.None, false) && attempts.Count == 2,
              "No document selection means no launch");
        Check(RecentFilesDialog.IsDoubleClick(documents[0], MouseButton.Left, documents[0], MouseButton.Left, 2) &&
              RecentFilesDialog.IsDoubleClick(documents[0], MouseButton.Right, documents[0], MouseButton.Right, 2) &&
              !RecentFilesDialog.IsDoubleClick(documents[0], MouseButton.Left, documents[1], MouseButton.Left, 2) &&
              !RecentFilesDialog.IsDoubleClick(documents[0], MouseButton.Left, documents[0], MouseButton.Right, 2) &&
              !RecentFilesDialog.IsDoubleClick(documents[0], MouseButton.Left, documents[0], MouseButton.Left, 1),
              "Recent double clicks require the same file and the same mouse button");
        dialog.Close();

        available = true;
        // Interact with the actual modal dialog after the async lookup.
        // No physical input or executable launch is injected.
        void OpenRecentDocument(Action request, ModifierKeys modifiers)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                var recent = window.OwnedWindows.Cast<Window>().OfType<RecentFilesDialog>().FirstOrDefault(x => x.IsVisible);
                if (recent is null) return;
                timer.Stop();
                Check(!window.IsLoadingRecentFiles && overlay.Visibility == Visibility.Collapsed && !progress.IsIndeterminate,
                      "The indicator is hidden before the modal dialog is shown");
                recent.TryHandleKey(Key.Enter, modifiers, false);
            };
            timer.Start();
            try
            {
                request();
                Check(window.IsLoadingRecentFiles && overlay.Visibility == Visibility.Visible,
                      "Both Recent gestures start with the busy indicator");
                PumpUntil(() => !window.IsVisible);
            }
            finally { timer.Stop(); }
        }

        model.Filter = "Recent example";
        PumpBindings();
        Check(model.SelectedEntry is null && model.VisibleRows.Single(row => row.IsShortcut).Id == entry.Id,
              "Filtered application has no explicit selection before the Recent dialog request");
        var recentFilter = (TextBox)window.FindName("FilterBox");
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        OpenRecentDocument(() => window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false, recentFilter), ModifierKeys.Shift);
        Check(reads == 3 && launches.Count == 1 && launches[0].Elevated && launches[0].Arguments.Last() == firstPath &&
              !window.IsVisible, "Alt+Enter from the filter without selection opens the modal Recent dialog and successful launch hides the launcher");
        Check(recentStore.Load().Shortcuts.Single(x => x.Id == entry.Id).LastLaunchUtcTicks is not null,
              "A successful Recent Files launch also records its parent application in recent order");

        window.Show();
        OpenRecentDocument(() => window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.Alt), ModifierKeys.None);
        Check(reads == 4 && launches.Count == 2 && !launches[1].Elevated &&
              launches[1].Arguments.Last() == firstPath && !window.IsVisible,
              "Alt+double left-click opens the same modal Recent dialog as Alt+Enter");

        window.Show();
        readStarted.Reset();
        releaseRead.Reset();
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.Alt);
        PumpUntil(() => readStarted.IsSet);
        window.Hide();
        window.Show();
        releaseRead.Set();
        PumpUntil(() => !window.IsLoadingRecentFiles);
        Check(reads == 5 && launches.Count == 2 && window.OwnedWindows.Count == 0 && window.IsVisible &&
              overlay.Visibility == Visibility.Collapsed,
              "Hiding and reopening during a lookup discards the stale dialog");

        window.Show();
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.None);
        Check(reads == 5 && launches.Count == 3 && !launches[2].Elevated &&
              launches[2].FileName == executable && !launches[2].Arguments.Contains(firstPath),
              "Unmodified double left-click still launches the application itself");

        window.Show();
        window.ActivateClickedShortcut(entry, MouseButton.Right, ModifierKeys.Alt);
        Check(reads == 5 && launches.Count == 4 && launches[3].Elevated &&
              launches[3].FileName == executable, "Alt+double right-click retains the existing elevated launch");

        window.Show();
        window.ActivateClickedShortcut(entry, MouseButton.Left, ModifierKeys.Alt | ModifierKeys.Shift);
        Check(reads == 5 && launches.Count == 5 && !launches[4].Elevated,
              "Only the exact Alt modifier opens Recent files");

        window.Show();
        model.SelectedTab = 0;
        var folder = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Mouse folder", "", root, null);
        model.SaveShortcut(folder);
        window.ActivateClickedShortcut(folder, MouseButton.Left, ModifierKeys.Alt);
        Check(reads == 5 && launches.Count == 6 && !launches[5].Elevated &&
              launches[5].Arguments.SequenceEqual(new[] { root }),
              "Alt+double left-click outside Applications preserves normal launching");
    }

    private static void CheckConfiguredWinHotkey()
    {
        var registration = new RegisteredHotkey(0xC0, 8);
        var gesture = new ConfiguredHotkeyGesture();
        gesture.Reset(Array.Empty<int>(), registration);
        bool Update(int key, bool down) => gesture.Update(key, down, registration);
        Check(!Update(0x5B, true) && Update(0xC0, true) &&
              !Update(0xC0, true) && !Update(0xC0, false) && !Update(0x5B, false),
              "Win+grave matches the registered OEM key once, even when Win is suppressed");
        Check(!Update(0x5C, true) && !Update(0xA0, true) &&
              !Update(0xC0, true) && !Update(0xC0, false) &&
              !Update(0xA0, false) && Update(0xC0, true) &&
              !Update(0xC0, false) && !Update(0x5C, false),
              "Right Win works, while unconfigured extra modifiers do not match");
        Check(!Update(0xC0, true) && !Update(0xC0, false),
              "Ordinary grave input cannot open the launcher");
        var other = new RegisteredHotkey(0xC0, 0x0B);
        gesture.Reset(Array.Empty<int>(), other);
        Check(!gesture.Update(0xA2, true, other) && !gesture.Update(0xA5, true, other) &&
              !gesture.Update(0x5C, true, other) && gesture.Update(0xC0, true, other),
              "Configured Ctrl+Alt+Win+grave requires the exact modifier combination");
        gesture.Reset(new[] { 0x5B, 0xC0 }, registration);
        Check(!Update(0xC0, true) && !Update(0xC0, false) && Update(0xC0, true),
              "Refreshing during a held hotkey does not activate on autorepeat");
        var nonWin = new RegisteredHotkey(0x20, 3);
        gesture.Reset(new[] { 0xA2, 0xA4 }, nonWin);
        Check(!gesture.Update(0x20, true, nonWin), "Non-Win hotkeys stay on native RegisterHotKey");
        registration.NoteHookPress(1000);
        Check(registration.ConsumeHookPress(1001) && !registration.ConsumeHookPress(1001),
              "A native WM_HOTKEY duplicate is consumed once");
        registration.NoteHookPress(2000);
        Check(!registration.ConsumeHookPress(1999) && registration.ConsumeHookPress(2000),
              "A prior native message cannot consume a later hook activation");
        registration.NoteHookPress(3000);
        Check(!registration.ConsumeHookPress(4000), "Unrelated later native activations are not coalesced");
    }

    private static void CheckWindowsKeyDiagnostics(string root)
    {
        var path = Path.Combine(root, "win-diagnostic-test.log");
        using (var diagnostics = new WindowsKeyDiagnostics(path))
        {
            diagnostics.Write("START test");
            diagnostics.Write("HOOK Win L down suppress=True");
            diagnostics.Write("HOOK Win L up suppress=True toggle=True");
            diagnostics.Write("END");
        }
        var contents = File.ReadAllText(path);
        Check(contents.Contains("START test") && contents.Contains("Win L down") &&
              contents.Contains("toggle=True") && contents.Contains("END"),
              "Win diagnostics asynchronously persist lifecycle and decision records before disposal");
    }

    private static void CheckWindowsKeyGesture(string root)
    {
        var gesture = new WindowsKeyGesture();
        const int left = WindowsKeyGesture.LeftWin, right = WindowsKeyGesture.RightWin;
        Check(gesture.Update(left, true, false, false) == (false, false) &&
              gesture.Update(left, false, false, false) == (false, false),
              "Win outside the foreground launcher passes through to Windows");
        Check(gesture.Update(left, true, true, false) == (true, false) && gesture.IsCapturing &&
              gesture.Update(left, true, true, false) == (true, false) &&
              gesture.Update(left, false, true, false) == (true, true) && !gesture.IsCapturing,
              "A solo left Win tap suppresses both edges and toggles exactly once despite repeat");
        Check(gesture.Update(right, true, true, false) == (true, false) &&
              gesture.Update(right, false, true, false) == (true, true),
              "Right Win is equivalent to left Win");
        gesture.Update(left, true, true, false);
        Check(gesture.Update(0x52, true, true, false) == (true, false) &&
              gesture.Update(0x52, true, true, false) == (true, false) &&
              gesture.Update(left, false, true, false) == (true, false) &&
              gesture.Update(0x52, false, false, false) == (true, false) && !gesture.IsCapturing,
              "Win-first chords cancel the toggle and cannot become ordinary launcher input");
        gesture.Update(left, true, true, false);
        Check(gesture.Update(0x41, true, true, false, alreadyDown: true) == (false, false) &&
              gesture.Update(left, false, true, false) == (true, false) &&
              gesture.Update(0x41, false, true, false) == (false, false),
              "A key already pressed before Win is not captured or left stuck");
        Check(gesture.Update(left, true, true, true) == (false, false) &&
              gesture.Update(left, false, true, false) == (false, false),
              "Modifier-first system chords pass through without toggling");
        gesture.Update(left, true, true, false);
        gesture.Cancel();
        Check(gesture.Update(left, false, false, false) == (true, false) && !gesture.IsCapturing,
              "Focus loss cancels the toggle but consumes the matching captured release");
        gesture.Update(left, true, false, false);
        Check(gesture.Update(left, true, true, false) == (false, false) &&
              gesture.Update(left, false, true, false) == (false, false),
              "A Win key initially pressed outside remains on the Windows path");
        gesture.Update(left, true, true, false);
        gesture.Update(right, true, true, false);
        Check(gesture.Update(left, false, true, false) == (true, false) &&
              gesture.Update(right, false, true, false) == (true, false),
              "Pressing both Win keys does not toggle the order");

        using var source = new System.Windows.Interop.HwndSource(
            new System.Windows.Interop.HwndSourceParameters("BadWolfLauncher Win key hook test")
            { Width = 1, Height = 1, WindowStyle = 0 });
        using var hook = new WindowsKeyHook(source.Handle, () => { });
        Check(!hook.IsCapturing && hook.HookThreadId != Environment.CurrentManagedThreadId,
              "Native low-level hook installs on its own message-loop thread");
        hook.Refresh();
        hook.CancelGesture();
        Check(!hook.IsCapturing, "Native hook refreshes without capturing an unrelated key");
        if (Environment.GetEnvironmentVariable("BADWOLF_TEST_NATIVE_WIN_KEY") == "1")
            CheckNativeWindowsKey(root);
    }

    // Opt-in native delivery test, enabled only on the isolated Windows CI
    // desktop. A lower-priority guard consumes our tagged test events if the
    // production hook misses one, so even a regression cannot open Start.
    private static void CheckNativeWindowsKey(string root)
    {
        var settingsStore = new SettingsStore(Path.Combine(root, "native-win-settings.json"));
        settingsStore.Save(new LauncherSettings
        {
            Hotkey = new HotkeySettings { Key = "Oem3", Ctrl = false, Alt = false, Shift = false, Win = true }
        });
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "native-win.db")), settingsStore);
        using var window = new MainWindow(model)
        {
            Width = 1100, Height = 700, ShowActivated = true, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.Show();
        try
        {
            window.Activate();
            PumpBindings();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (NativeForegroundWindow() != hwnd)
            {
                Console.WriteLine("SKIP: Native Win key delivery (no interactive foreground test window)");
                return;
            }

            var forwarded = 0;
            const int marker = 0x42574C54;
            NativeHookProc guard = (code, message, data) =>
            {
                if (code >= 0 && Marshal.ReadIntPtr(data, 16) == new IntPtr(marker))
                {
                    Interlocked.Increment(ref forwarded);
                    return new IntPtr(1);
                }
                return NativeCallNextHook(IntPtr.Zero, code, message, data);
            };
            var guardHandle = NativeSetHook(13, guard, NativeModule(null), 0);
            Check(guardHandle != IntPtr.Zero, "Native test fallback hook installed");
            try
            {
                // The exact Win+grave combination may already be registered
                // by the Windows runner or another application (ERROR_HOTKEY_ALREADY_REGISTERED).
                // Keep the production conflict check intact. Prefer the actual
                // user-reported combination, then test another free Win chord.
                ushort triggerKey = 0;
                foreach (var candidate in new[] { Key.Oem3, Key.F11, Key.F10, Key.F8, Key.F7, Key.F6 })
                {
                    model.SaveSettings(model.Settings with
                    {
                        Hotkey = model.Settings.Hotkey with { Key = candidate.ToString() }
                    });
                    try
                    {
                        window.EnsureGlobalHotkey();
                        triggerKey = checked((ushort)KeyInterop.VirtualKeyFromKey(candidate));
                        Console.WriteLine($"Native configured hotkey: Win+{candidate}");
                        break;
                    }
                    catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 1409 })
                    {
                        Console.WriteLine($"Native configured hotkey Win+{candidate} is already registered; trying another key.");
                    }
                }
                Check(triggerKey != 0, "A free Win-modified hotkey can be registered");
                window.EnsureWindowsKeyHook();
                Check(model.Settings.EnableModifierHotkey && !HasRegisteredKeyboardRawInput(),
                      "Production shared hook enables Ctrl+Alt+Win without registering keyboard Raw Input");
                var toggles = 0;
                model.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.SortByRecent)) toggles++;
                };
                void Tap(ushort key, int expected)
                {
                    Check(NativeForegroundWindow() == hwnd, "Native Win test still owns foreground");
                    var task = System.Threading.Tasks.Task.Run(() => NativeSendInput(2, new[]
                    {
                        NativeInput.Win(key, false, marker), NativeInput.Win(key, true, marker)
                    }, Marshal.SizeOf<NativeInput>()));
                    PumpUntil(() => task.IsCompleted);
                    Check(task.GetAwaiter().GetResult() == 2, "Native test submits both Win edges");
                    PumpUntil(() => Volatile.Read(ref toggles) >= expected || Volatile.Read(ref forwarded) != 0);
                    Check(Volatile.Read(ref toggles) == expected && Volatile.Read(ref forwarded) == 0 &&
                          model.SortByRecent == (expected % 2 == 1),
                          "Native Win down/up are swallowed and toggle the actual main window exactly once");
                }
                Tap(WindowsKeyGesture.LeftWin, 1);
                window.EnsureWindowsKeyHook();
                Tap(WindowsKeyGesture.RightWin, 2);
                // The fallback guard prevents native WM_HOTKEY delivery,
                // reproducing the case where the shared hook alone must work.
                void SendConfiguredWinHotkey(int expectedForwarded)
                {
                    var before = Volatile.Read(ref forwarded);
                    var task = System.Threading.Tasks.Task.Run(() => NativeSendInput(4, new[]
                    {
                        NativeInput.Win(WindowsKeyGesture.LeftWin, false, marker),
                        NativeInput.Win(triggerKey, false, marker),
                        NativeInput.Win(triggerKey, true, marker),
                        NativeInput.Win(WindowsKeyGesture.LeftWin, true, marker)
                    }, Marshal.SizeOf<NativeInput>()));
                    PumpUntil(() => task.IsCompleted);
                    Check(task.GetAwaiter().GetResult() == 4, "Native configured Win hotkey submits all four edges");
                    if (expectedForwarded != 0)
                        PumpUntil(() => Volatile.Read(ref forwarded) >= before + expectedForwarded);
                    PumpBindings();
                    Check(Volatile.Read(ref forwarded) == before + expectedForwarded && toggles == 2,
                          "Configured Win hotkey never toggles recent order; only foreground captured edges are suppressed");
                }
                SendConfiguredWinHotkey(0);
                window.Hide();
                PumpUntil(() => NativeForegroundWindow() != hwnd);
                SendConfiguredWinHotkey(4);
                PumpUntil(() => window.IsVisible);
                Check(window.IsVisible && !model.SortByRecent && toggles == 2,
                      "Registered Win hotkey opens the hidden launcher even without WM_HOTKEY");

                window.Hide();
                PumpUntil(() => NativeForegroundWindow() != hwnd);
                void SendChord(bool extra)
                {
                    var before = Volatile.Read(ref forwarded);
                    var inputs = new List<NativeInput>
                    {
                        NativeInput.Win(0xA2, false, marker),
                        NativeInput.Win(0xA4, false, marker),
                        NativeInput.Win(WindowsKeyGesture.LeftWin, false, marker)
                    };
                    if (extra)
                    {
                        inputs.Add(NativeInput.Win(0x78, false, marker));
                        inputs.Add(NativeInput.Win(0x78, true, marker));
                    }
                    inputs.Add(NativeInput.Win(WindowsKeyGesture.LeftWin, true, marker));
                    inputs.Add(NativeInput.Win(0xA4, true, marker));
                    inputs.Add(NativeInput.Win(0xA2, true, marker));
                    var task = System.Threading.Tasks.Task.Run(() =>
                        NativeSendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<NativeInput>()));
                    PumpUntil(() => task.IsCompleted);
                    Check(task.GetAwaiter().GetResult() == (uint)inputs.Count,
                          "Native modifier chord submits every edge");
                    PumpUntil(() => Volatile.Read(ref forwarded) >= before + inputs.Count);
                    Check(Volatile.Read(ref forwarded) == before + inputs.Count,
                          "Shared hook passes the hidden-window chord through to the next hook");
                    PumpBindings();
                }
                SendChord(true);
                Check(!window.IsVisible, "A native chord with an extra key leaves the launcher hidden");
                SendChord(false);
                PumpUntil(() => window.IsVisible);
                Check(window.IsVisible && toggles == 2 && !model.SortByRecent,
                      "Native Ctrl+Alt+Win still opens the hidden launcher without changing the order");
                Check(!HasRegisteredKeyboardRawInput(),
                      "Opening from the modifier-only shortcut does not register keyboard Raw Input");
            }
            finally
            {
                NativeUnhook(guardHandle);
                GC.KeepAlive(guard);
            }
        }
        finally { window.Hide(); }
    }

    private delegate IntPtr NativeHookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeInput
    {
        public uint Type;
        public NativeInputUnion Data;
        public static NativeInput Win(ushort key, bool up, int marker) => new()
        {
            Type = 1,
            Data = new NativeInputUnion { Mouse = new NativeMouseInput(), Keyboard = new NativeKeyboardInput
            {
                VirtualKey = key, Scan = 0,
                Flags = (key is 0x5B or 0x5C or 0xA3 or 0xA5 ? 1u : 0u) | (up ? 2u : 0u),
                Time = 0, ExtraInfo = new UIntPtr((uint)marker)
            }}
        };
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct NativeInputUnion
    {
        [FieldOffset(0)] public NativeKeyboardInput Keyboard;
        // INPUT's native union is sized by MOUSEINPUT, not KEYBDINPUT.
        [FieldOffset(0)] public NativeMouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeKeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public UIntPtr ExtraInfo;

        public NativeMouseInput()
        {
            X = Y = 0;
            MouseData = Flags = Time = 0;
            ExtraInfo = UIntPtr.Zero;
        }
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr NativeSetHook(int type, NativeHookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", EntryPoint = "UnhookWindowsHookEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeUnhook(IntPtr hook);
    [DllImport("user32.dll", EntryPoint = "CallNextHookEx")]
    private static extern IntPtr NativeCallNextHook(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr NativeModule(string? name);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr NativeForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint NativeSendInput(uint count, [In] NativeInput[] inputs, int size);

    private static bool HasRegisteredKeyboardRawInput()
    {
        uint count = 0;
        var size = (uint)(IntPtr.Size == 8 ? 16 : 12);
        var result = NativeRegisteredRawInputDevices(IntPtr.Zero, ref count, size);
        Check(result != uint.MaxValue && count <= 4096, "Query registered Raw Input device count");
        if (count == 0) return false;
        var buffer = Marshal.AllocHGlobal(checked((int)(count * size)));
        try
        {
            result = NativeRegisteredRawInputDevices(buffer, ref count, size);
            Check(result != uint.MaxValue && result <= count, "Read registered Raw Input devices");
            for (var i = 0; i < (int)result; i++)
            {
                var offset = i * (int)size;
                if (Marshal.ReadInt16(buffer, offset) == 1 && Marshal.ReadInt16(buffer, offset + 2) == 6)
                    return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("user32.dll", EntryPoint = "GetRegisteredRawInputDevices", SetLastError = true)]
    private static extern uint NativeRegisteredRawInputDevices(IntPtr devices, ref uint count, uint size);

    private static void CheckRecentOrder(string root)
    {
        var store = new ShortcutStore(Path.Combine(root, "recent-view.db"));
        var model = new MainViewModel(store, new SettingsStore(Path.Combine(root, "recent-view-settings.json")));
        var launched = new List<LaunchPlan>();
        var succeeds = false;
        using var window = new MainWindow(model, plan => { launched.Add(plan); return succeeds; });
        window.ShowActivated = false;
        window.Left = -10000;
        window.Top = -10000;
        window.Show();
        var filter = (TextBox)window.FindName("FilterBox");
        var sortButton = (Button)window.FindName("SortOrderButton");
        var rootDrop = (Border)window.FindName("RootDropArea");
        var file = Path.Combine(root, "recent-view.txt");
        var exe = Path.Combine(root, "recent-view.exe");
        File.WriteAllText(file, "");
        File.WriteAllText(exe, "");
        var targets = new[] { root, file, "https://example.com/", exe };
        var first = new Shortcut[4];
        var second = new Shortcut[4];
        var never = new Shortcut[4];
        var groups = new ShortcutGroup[4];
        for (var i = 0; i < 4; i++)
        {
            var kind = (ShortcutKind)i;
            model.SelectedTab = i;
            groups[i] = new ShortcutGroup(Guid.NewGuid(), kind, "Hidden");
            model.SaveGroup(groups[i]);
            first[i] = new Shortcut(Guid.NewGuid(), kind, "First used", "", targets[i], groups[i].Id);
            second[i] = new Shortcut(Guid.NewGuid(), kind, "Second used", "", targets[i], null);
            never[i] = new Shortcut(Guid.NewGuid(), kind, "Never used", "", targets[i], null);
            model.SaveShortcut(first[i]);
            model.SaveShortcut(second[i]);
            model.SaveShortcut(never[i]);
            model.ToggleGroup(groups[i].Id);
            var now = DateTime.UtcNow.Ticks;
            model.RecordLaunch(second[i].Id, now - 10);
            model.RecordLaunch(first[i].Id, now);
        }
        model.SelectedTab = 0;
        PumpBindings();
        var normal = model.VisibleRows.Select(x => x.Id).ToArray();
        Check(!normal.Contains(first[0].Id) && normal.Contains(groups[0].Id) &&
              Equals(sortButton.Content, "Order: Custom"), "Normal order initially retains collapsed groups");

        var tabs = (TabControl)window.FindName("Tabs");
        void PumpTabFocus()
        {
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }

        void CheckTabSwitch(Key key, ModifierKeys modifiers, int expected, string query, Shortcut[] matches)
        {
            // Start with a selected card, not merely an empty filter.
            if (model.IsLibraryTab)
                model.SelectedRow = model.VisibleRows.Single(row => row.Id == matches[model.SelectedTab].Id);
            Check(window.TrySwitchTab(key, modifiers), "The tab shortcut is handled");
            PumpTabFocus();
            var processFilter = ((ProcessWatchPanel)window.FindName("ProcessPanel")).FilterInput;
            Check(model.SelectedTab == expected && tabs.SelectedIndex == expected &&
                  model.Filter == query && filter.Text == query &&
                  model.SelectedRow is null &&
                  (expected >= 4 ? model.VisibleRows.Count == 0 :
                    model.VisibleRows.Where(row => row.IsShortcut).Select(row => row.Id)
                      .SequenceEqual(new[] { matches[expected].Id })) &&
                  (expected == 5 ? ((DailyNotesPanel)window.FindName("DailyNotes")).IsKeyboardFocusWithin ||
                    FocusManager.GetFocusedElement(window) is TextBox noteText && noteText.AcceptsReturn :
                    ReferenceEquals(FocusManager.GetFocusedElement(window), expected == 4 ? processFilter : filter)),
                  $"{(model.SortByRecent ? "Recent" : "Custom")} tab shortcut {modifiers}+{key} selects tab {expected}, preserves the filter and restores its focus");
        }

        void CheckCycles(string query, Shortcut[] matches)
        {
            // Both loops start at Applications (3), wrap in opposite
            // directions, and visit all six tabs exactly once.
            foreach (var expected in new[] { 4, 5, 0, 1, 2, 3 })
                CheckTabSwitch(Key.Tab, ModifierKeys.Control, expected, query, matches);
            foreach (var expected in new[] { 2, 1, 0, 5, 4, 3 })
                CheckTabSwitch(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift, expected, query, matches);
        }
        // Matching descendants of collapsed groups must remain visible on
        // every tab under the same query, without altering expansion state.
        filter.Text = "first";
        PumpBindings();
        for (var i = 0; i < 4; i++)
        {
            model.SelectedTab = i;
            PumpBindings();
            Check(model.Filter == "first" && filter.Text == "first" && model.IsFiltering &&
                  model.VisibleRows.Where(row => row.IsShortcut).Select(row => row.Id).SequenceEqual(new[] { first[i].Id }) &&
                  model.VisibleRows.Any(row => row.Id == groups[i].Id) &&
                  model.SelectedRow is null && !model.CanArrange,
                  $"Custom order applies the shared filter only to the current tab {i}");
            model.SelectedRow = model.VisibleRows.Single(row => row.Id == first[i].Id);
        }

        CheckCycles("first", first);

        // Verify the existing numbered shortcuts still share this path,
        // including the numeric keypad and exact modifier matching.
        for (var i = 0; i < 4; i++)
            CheckTabSwitch((Key)((int)Key.D1 + i), ModifierKeys.Control, i, "first", first);
        for (var i = 0; i < 4; i++)
            CheckTabSwitch((Key)((int)Key.NumPad1 + i), ModifierKeys.Control, i, "first", first);
        Check(!window.TrySwitchTab(Key.Tab, ModifierKeys.None) &&
              !window.TrySwitchTab(Key.Tab, ModifierKeys.Shift) &&
              !window.TrySwitchTab(Key.Tab, ModifierKeys.Alt) &&
              !window.TrySwitchTab(Key.Tab, ModifierKeys.Control | ModifierKeys.Alt) &&
              !window.TrySwitchTab(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt) &&
              !window.TrySwitchTab(Key.D1, ModifierKeys.None) &&
              !window.TrySwitchTab(Key.D1, ModifierKeys.Control | ModifierKeys.Shift) &&
              !window.TrySwitchTab(Key.D7, ModifierKeys.Control) && model.SelectedTab == 3,
              "Normal Tab traversal, Alt+Tab, other modifier combinations and unavailable tab numbers are not consumed");

        // Start a real card-navigation gesture and then switch tabs.
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        Check(window.TryNavigateShortcuts(Key.Down, ModifierKeys.None, filter) &&
              model.SelectedEntry?.Id == first[3].Id,
              "Down selects a matching card before cyclic navigation");
        CheckTabSwitch(Key.Tab, ModifierKeys.Control, 4, "first", first);
        CheckTabSwitch(Key.Tab, ModifierKeys.Control, 5, "first", first);
        CheckTabSwitch(Key.Tab, ModifierKeys.Control, 0, "first", first);
        CheckTabSwitch(Key.D5, ModifierKeys.Control, 4, "first", first);
        CheckTabSwitch(Key.D6, ModifierKeys.Control, 5, "first", first);
        CheckTabSwitch(Key.NumPad1, ModifierKeys.Control, 0, "first", first);

        filter.Text = "no matching shortcut";
        PumpBindings();
        Check(window.TrySwitchTab(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift),
              "Reverse tab switching works even with no matches");
        PumpTabFocus();
        Check(model.SelectedTab == 5 && tabs.SelectedIndex == 5 &&
              model.Filter == "no matching shortcut" && filter.Text == model.Filter &&
              model.VisibleRows.Count == 0 &&
              FocusManager.GetFocusedElement(window) is TextBox noteFocus && noteFocus.AcceptsReturn,
              "An empty shared filter result still allows cyclic navigation and restores focus");
        model.SelectedTab = 0;
        PumpBindings();
        Check(model.Filter == "no matching shortcut" && filter.Text == model.Filter &&
              model.VisibleRows.Count == 0 && model.IsEmpty && model.SelectedRow is null,
              "An empty filtered result remains empty when switching tabs");

        // A later edit is shared in both directions. Clearing the filter
        // restores each tab's ordinary collapsed-group visibility.
        filter.Text = "second";
        PumpBindings();
        model.SelectedTab = 3;
        PumpBindings();
        Check(model.Filter == "second" && filter.Text == "second" &&
              model.VisibleRows.Single(row => row.IsShortcut).Id == second[3].Id,
              "Editing the filter on one tab updates the query used on another");
        filter.Text = "";
        PumpBindings();
        model.SelectedTab = 0;
        PumpBindings();
        Check(model.Filter == "" && !model.IsFiltering && model.CanArrange &&
              model.VisibleRows.Select(row => row.Id).SequenceEqual(normal) &&
              store.Load().Groups.All(group => !group.IsExpanded),
              "Clearing the shared filter restores the original custom order and group state");

        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        window.ToggleRecentOrder();
        PumpBindings();
        Check(model.SortByRecent && Equals(sortButton.Content, "Order: Recent") &&
              rootDrop.Visibility == Visibility.Collapsed &&
              ReferenceEquals(FocusManager.GetFocusedElement(window), filter),
              "Recent mode is visibly indicated and preserves filter focus");
        for (var i = 0; i < 4; i++)
        {
            model.SelectedTab = i;
            PumpBindings();
            Check(model.SortByRecent && model.VisibleRows.Select(x => x.Id)
                      .SequenceEqual(new[] { first[i].Id, second[i].Id, never[i].Id }) &&
                  model.VisibleRows.All(x => x.IsShortcut && x.Depth == 0),
                  $"Recent order is flat and independent in tab {i}");
            model.SelectedRow = model.VisibleRows[1];
            Check(!model.CanReorder && !model.CanDrop(second[i].Id, null, DropPlacement.Root),
                  $"Manual reordering is disabled in recent order on tab {i}");
        }
        filter.Text = "second";
        PumpBindings();
        for (var i = 0; i < 4; i++)
        {
            model.SelectedTab = i;
            PumpBindings();
            Check(model.SortByRecent && model.Filter == "second" && filter.Text == "second" &&
                  model.VisibleRows.Single().Id == second[i].Id && model.SelectedRow is null,
                  $"Recent order applies the same shared filter on tab {i}");
            model.SelectedRow = model.VisibleRows.Single();
        }
        CheckCycles("second", second);
        model.Filter = "";
        PumpBindings();
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == never[3].Id);
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, null) &&
              store.Load().Shortcuts.Single(x => x.Id == never[3].Id).LastLaunchUtcTicks is null,
              "Cancelled launches do not update recent history");
        succeeds = true;
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, null) &&
              !window.IsVisible && store.Load().Shortcuts.Single(x => x.Id == never[3].Id).LastLaunchUtcTicks is not null,
              "Accepted launches update persistent recency and hide the window");
        window.Show();
        PumpBindings();
        Check(model.VisibleRows.First().Id == never[3].Id, "Reopening retains recent mode and the newest accepted launch is first");
        model.SelectedTab = 0;
        PumpBindings();
        window.ToggleRecentOrder();
        PumpBindings();
        Check(!model.SortByRecent && model.VisibleRows.Select(x => x.Id).SequenceEqual(normal) &&
              rootDrop.Visibility == Visibility.Visible &&
              store.Load().Groups.All(x => !x.IsExpanded),
              "Toggling back restores exact custom order and original group expansion");
        window.Hide();
    }

    private static void CheckArrowNavigation(string root)
    {
        var store = new ShortcutStore(Path.Combine(root, "arrow-navigation.db"));
        var model = new MainViewModel(store,
            new SettingsStore(Path.Combine(root, "arrow-navigation-settings.json")));
        var launched = new List<LaunchPlan>();
        using var window = new MainWindow(model, plan => { launched.Add(plan); return false; });
        window.ShowActivated = false;
        window.Left = -10000;
        window.Top = -10000;
        window.Width = 1100;
        window.Height = 700;
        window.Show();
        var filter = (TextBox)window.FindName("FilterBox");
        var list = (ListBox)window.FindName("LibraryList");

        void PumpLayout()
        {
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }

        DependencyObject? Focused() => FocusManager.GetFocusedElement(window) as DependencyObject;
        bool Arrow(Key key, ModifierKeys modifiers = ModifierKeys.None) =>
            window.TryNavigateShortcuts(key, modifiers, Focused());
        void CheckSelection(Guid id, string message)
        {
            Check(model.SelectedEntry?.Id == id &&
                  list.SelectedItem is TreeRowViewModel selected && selected.Id == id &&
                  Focused() is ListBoxItem item && item.DataContext is TreeRowViewModel focused && focused.Id == id,
                  message);
        }

        PumpLayout();
        Check(Arrow(Key.Down) && ReferenceEquals(Focused(), filter) && !model.HasSelection,
              "Down on an empty library retains the filter focus");
        var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Keyboard navigation group");
        model.SaveGroup(group);
        var cards = Enumerable.Range(1, 9).Select(number =>
            new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, $"Match {number}", "", root, group.Id)).ToArray();
        foreach (var card in cards) model.SaveShortcut(card);
        var hiddenGroup = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Collapsed group");
        model.SaveGroup(hiddenGroup);
        model.SaveShortcut(new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Hidden shortcut", "", root, hiddenGroup.Id));
        model.ToggleGroup(hiddenGroup.Id);
        PumpLayout();
        Check(window.TryFocusFilter(Key.F3, ModifierKeys.None) && !Arrow(Key.Left) &&
              !Arrow(Key.Right) && !Arrow(Key.Up) && !Arrow(Key.Down, ModifierKeys.Control),
              "Other arrows and modified Down retain normal filter behavior");
        Check(Arrow(Key.Down), "Down transfers focus into the library");
        CheckSelection(cards[0].Id, "Down skips group headers and selects the first visible shortcut");

        Rect Slot(Shortcut card) =>
            System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(
                (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(model.VisibleRows.Single(x => x.Id == card.Id)));
        var firstRow = Slot(cards[0]).Top;
        var nextRow = Array.FindIndex(cards, card => Slot(card).Top > firstRow + 0.5);
        Check(nextRow >= 2, "Navigation test renders multiple columns and rows");
        Check(Arrow(Key.Right), "Right navigates within a row");
        CheckSelection(cards[1].Id, "Right selects the adjacent card");
        Check(Arrow(Key.Left), "Left navigates within a row");
        CheckSelection(cards[0].Id, "Left selects the previous card");
        Check(Arrow(Key.Down), "Down navigates between rows");
        CheckSelection(cards[nextRow].Id, "Down selects the card in the next row");
        Check(Arrow(Key.Up), "Up navigates between rows");
        CheckSelection(cards[0].Id, "Up selects the card above");
        Check(Arrow(Key.Left) && model.SelectedEntry?.Id == cards[0].Id,
              "Horizontal navigation stops at the row boundary");
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, null) && launched.Count == 1,
              "Enter launches the keyboard-selected card");

        void FocusGroup(Guid id)
        {
            var row = model.VisibleRows.Single(x => x.Id == id);
            model.SelectedRow = row;
            list.ScrollIntoView(row);
            PumpLayout();
            var header = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            FocusManager.SetFocusedElement(window, header);
            header.Focus();
        }

        void CheckGroup(bool expanded, string message)
        {
            Check(model.SelectedRow is { IsGroup: true } selected && selected.Id == group.Id &&
                  selected.Expanded == expanded &&
                  list.SelectedItem is TreeRowViewModel current && current.Id == group.Id &&
                  Focused() is ListBoxItem focused && focused.DataContext is TreeRowViewModel focusedRow &&
                  focusedRow.Id == group.Id &&
                  model.VisibleRows.Any(x => x.Id == cards[0].Id) == expanded &&
                  store.Load().Groups.Single(x => x.Id == group.Id).IsExpanded == expanded,
                  message);
        }

        FocusGroup(group.Id);
        Check(Arrow(Key.Left), "Left on an expanded group is handled");
        PumpLayout();
        CheckGroup(false, "Left collapses the group, persists the state and preserves header focus");
        Check(Arrow(Key.Left), "Repeated Left on a collapsed group is consumed");
        CheckGroup(false, "Left is idempotent and does not reopen a collapsed group");
        Check(Arrow(Key.Right), "Right on a collapsed group is handled");
        PumpLayout();
        CheckGroup(true, "Right expands the group, persists the state and preserves header focus");
        Check(Arrow(Key.Right), "Repeated Right on an expanded group is consumed");
        CheckGroup(true, "Right is idempotent and does not collapse an expanded group");
        Check(!Arrow(Key.Left, ModifierKeys.Control) && !Arrow(Key.Right, ModifierKeys.Shift),
              "Modified group arrows remain available to their existing handlers");

        model.Filter = "Match 8";
        PumpLayout();
        FocusGroup(group.Id);
        Check(Arrow(Key.Left) && model.VisibleRows.Any(x => x.Id == cards[7].Id) &&
              store.Load().Groups.Single(x => x.Id == group.Id).IsExpanded,
              "Group arrows during filtering preserve visible matches and stored expansion");

        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        Check(Arrow(Key.Down), "Down uses filtered results");
        CheckSelection(cards[7].Id, "Only the matching shortcut is selected");
        Check(Arrow(Key.Down) && model.SelectedEntry?.Id == cards[7].Id,
              "Arrows do not navigate into hidden or filtered-out shortcuts");
        Check(window.TryFocusFilter(Key.F3, ModifierKeys.None) && filter.Text == "Match 8" &&
              ReferenceEquals(Focused(), filter), "F3 returns focus to the unchanged filter");
        model.Filter = "no matching entries";
        PumpLayout();
        Check(Arrow(Key.Down) && ReferenceEquals(Focused(), filter) && !model.HasSelection,
              "Down with no matches leaves the filter focused");

        var slots = new[] { new Rect(0, 0, 240, 84), new Rect(250, 0, 240, 84),
            new Rect(500, 0, 240, 84), new Rect(22, 152, 238, 84), new Rect(270, 152, 238, 84),
            new Rect(0, 246, 232, 84) };
        Check(AdaptiveLibraryPanel.FindAdjacentCard(slots, 2, Key.Down) == 4 &&
              AdaptiveLibraryPanel.FindAdjacentCard(slots, 4, Key.Down) == 5,
              "Vertical movement chooses the closest card in a shorter or differently indented row");
        Check(AdaptiveLibraryPanel.FindAdjacentCard(slots, 2, Key.Right) == -1 &&
              AdaptiveLibraryPanel.FindAdjacentCard(slots, 0, Key.Up) == -1,
              "Directional navigation never wraps beyond a grid boundary");
        window.Hide();
    }

    private static void CheckFilterAndKeyboardLaunch(string root)
    {
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "keyboard-launch.db")),
            new SettingsStore(Path.Combine(root, "keyboard-launch-settings.json")));
        var launched = new List<LaunchPlan>();
        var launchSucceeds = false;
        using var window = new MainWindow(model, launch: plan =>
        {
            launched.Add(plan);
            return launchSucceeds;
        });
        window.ShowActivated = false;
        window.Left = -10000;
        window.Top = -10000;
        var filter = (TextBox)window.FindName("FilterBox");
        var tabs = (TabControl)window.FindName("Tabs");

        void PumpFocus()
        {
            window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        }

        bool FilterFocused() => ReferenceEquals(FocusManager.GetFocusedElement(window), filter);
        model.Filter = "previous session";
        window.Show();
        PumpFocus();
        Check(model.Filter == "" && filter.Text == "" && FilterFocused(),
              "Showing the launcher clears and focuses the filter");

        filter.Text = "folders";
        PumpBindings();
        tabs.SetCurrentValue(TabControl.SelectedIndexProperty, 1);
        PumpFocus();
        Check(model.SelectedTab == 1 && model.Filter == "folders" && filter.Text == "folders" && FilterFocused(),
              "Selecting a different tab preserves and focuses the shared filter");
        filter.Text = "files";
        PumpBindings();
        model.SelectedTab = 0;
        PumpFocus();
        Check(model.Filter == "files" && filter.Text == "files" && FilterFocused(),
              "Returning to a tab uses the latest shared filter rather than an earlier tab-specific value");
        model.Filter = "keep for F3";
        PumpBindings();
        Check(window.TryFocusFilter(Key.F3, ModifierKeys.None) && filter.Text == "keep for F3" &&
              filter.SelectionLength == filter.Text.Length, "F3 still selects existing filter text");
        window.Hide();
        window.Show();
        PumpFocus();
        Check(model.Filter == "" && filter.Text == "" && FilterFocused(),
              "Reopening a hidden launcher clears and focuses the filter again");

        var folder = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Keyboard folder", "", root, null);
        model.SaveShortcut(folder);
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter) &&
              launched.Count == 1 && !launched[^1].Elevated &&
              launched[^1].Arguments.SequenceEqual(new[] { root }),
              "Shift+Enter retains Explorer's non-elevated behavior");

        model.SelectedTab = 3;
        PumpFocus();
        var exe = Path.Combine(root, "keyboard-launch.exe");
        File.WriteAllText(exe, "Test fixture; never executed.");
        const string args = "--profile \"Work profile\"";
        var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Keyboard application", "", exe, null,
            LaunchArguments: args);
        model.SaveShortcut(entry);
        PumpBindings();
        Check(FilterFocused(), "The filter can retain focus with a selected shortcut");
        var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Keyboard group");
        model.SaveGroup(group);
        var another = entry with { Id = Guid.NewGuid(), Name = "Keyboard second application", LaunchArguments = "--second", GroupId = group.Id };
        model.SaveShortcut(another);
        var hiddenGroup = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Hidden group");
        model.SaveGroup(hiddenGroup);
        var hidden = entry with { Id = Guid.NewGuid(), Name = "Hidden application", LaunchArguments = "--hidden", GroupId = hiddenGroup.Id };
        model.SaveShortcut(hidden);
        model.ToggleGroup(hiddenGroup.Id);
        // Put the collapsed group ahead of the first ordinary card. Its
        // hidden child must never be treated as the first visible shortcut.
        model.MoveSelected(-1);
        model.MoveSelected(-1);
        Check(model.VisibleRows[0].Id == hiddenGroup.Id &&
              !model.VisibleRows.Any(x => x.Id == hidden.Id) &&
              model.VisibleRows.First(x => x.IsShortcut).Id == entry.Id,
              "The launch fixture begins with a collapsed group before the first visible card");
        void CheckApplicationLaunch(ModifierKeys modifiers, string arguments, DependencyObject focused, string message)
        {
            var before = launched.Count;
            Check(window.TryHandleLaunchShortcut(Key.Enter, modifiers, false, focused) &&
                  launched.Count == before + 1 && launched[^1].FileName == exe &&
                  launched[^1].Elevated == (modifiers == ModifierKeys.Shift) &&
                  launched[^1].RawArguments == arguments && launched[^1].WorkingDirectory == root,
                  message);
        }

        model.SelectedRow = model.VisibleRows.Single(x => x.Id == another.Id);
        PumpFocus();
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        CheckApplicationLaunch(ModifierKeys.None, "--second", filter,
              "Enter from the filter launches the selected card instead of the first visible card");
        CheckApplicationLaunch(ModifierKeys.Shift, "--second", filter,
              "Shift+Enter from the filter elevates the selected card instead of the first visible card");
        Check(model.SelectedEntry?.Id == another.Id && FilterFocused(),
              "A cancelled launch preserves the selected card and filter focus");

        model.SelectedRow = null;
        CheckApplicationLaunch(ModifierKeys.None, args, filter,
              "Enter from the filter opens the first visible shortcut without a selection");
        CheckApplicationLaunch(ModifierKeys.Shift, args, filter,
              "Shift+Enter from the filter elevates the first visible shortcut without a selection");
        Check(window.IsVisible, "A cancelled launch leaves the launcher open");
        var launchCount = launched.Count;
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, true, filter) &&
              window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, true, filter) &&
              launched.Count == launchCount, "Held Enter does not repeat either launch");
        Check(!window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Control, false, filter) &&
              !window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Alt, false, filter) &&
              !window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift | ModifierKeys.Control, false, filter) &&
              launched.Count == launchCount, "Other Enter modifier combinations do not launch");

        var list = (ListBox)window.FindName("LibraryList");
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == group.Id);
        Check(!window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, list) &&
              !window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, list) && launched.Count == launchCount,
              "Enter outside the filter does not launch a selected group");
        CheckApplicationLaunch(ModifierKeys.None, args, filter,
              "A selected group header is not a shortcut selection; the filter uses the first visible shortcut");
        CheckApplicationLaunch(ModifierKeys.Shift, args, filter,
              "Shift+Enter from the filter also skips a selected group header");
        model.SelectedRow = null;
        launchCount = launched.Count;
        Check(!window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, list) &&
              !window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, list) && launched.Count == launchCount,
              "Enter outside the filter does not launch without a selected shortcut");

        model.SelectedRow = model.VisibleRows.Single(x => x.Id == entry.Id);
        model.Filter = "second";
        PumpFocus();
        Check(model.SelectedEntry is null && model.VisibleRows.Count(row => row.IsShortcut) == 1,
              "Changing the filter clears the previous selection and excludes nonmatching cards");
        CheckApplicationLaunch(ModifierKeys.None, "--second", filter,
              "Enter uses the first matching card and skips its group header");
        CheckApplicationLaunch(ModifierKeys.Shift, "--second", filter,
              "Shift+Enter elevates the first filtered result");
        launchCount = launched.Count;
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, true, filter) &&
              window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, true, filter) &&
              launched.Count == launchCount, "Held Enter in the filter never repeats a launch");
        model.Filter = "no matching entries";
        PumpFocus();
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter) &&
              launched.Count == launchCount && FilterFocused(),
              "Enter and Shift+Enter with no filter matches do nothing");
        model.Filter = "";
        PumpFocus();
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == another.Id);
        CheckApplicationLaunch(ModifierKeys.None, "--second", list,
              "Enter outside the filter still launches the selected card rather than the first card");

        model.RecordLaunch(entry.Id);
        model.ToggleRecentOrder();
        PumpFocus();
        Check(model.SortByRecent && model.VisibleRows.First().Id == entry.Id &&
              model.SelectedEntry?.Id == another.Id, "Recent order preserves the selected non-first shortcut");
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        CheckApplicationLaunch(ModifierKeys.None, "--second", filter,
              "Recent order also prioritizes the selected shortcut");
        CheckApplicationLaunch(ModifierKeys.Shift, "--second", filter,
              "Recent order also prioritizes the selected shortcut for elevated launches");
        model.SelectedRow = null;
        CheckApplicationLaunch(ModifierKeys.None, args, filter,
              "Without a selection, Recent order uses its first visible shortcut");
        model.ToggleRecentOrder();

        model.SelectedTab = 2;
        PumpFocus();
        const string url = "https://example.com/";
        model.SaveShortcut(new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Keyboard website", "", url, null));
        launchCount = launched.Count;
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter) && launched.Count == launchCount,
              "Shift+Enter on websites is a no-op, matching the mouse");
        launchSucceeds = true;
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              launched.Count == launchCount + 1 && launched[^1].FileName == url && !window.IsVisible,
              "Successful keyboard launch hides the launcher just like a double click");
    }

    private sealed class TestWebsiteFocusApi : IWebsiteFocusApi
    {
        public IntPtr Foreground { get; set; }
        public string? Executable { get; set; } = @"C:\Browser\browser.exe";
        public List<WebsiteWindow> Windows { get; } = new();
        public List<uint> Grants { get; } = new();
        public List<WebsiteWindow> Activations { get; } = new();
        public Action? OnFind { get; set; }
        public Action? OnActivate { get; set; }
        public bool ThrowOnActivate { get; set; }
        public bool ThrowOnResolve { get; set; }
        public bool ActivationAllowed { get; set; } = true;
        public IntPtr RemoteWindow { get; set; }
        public uint RemoteProcessId { get; set; }
        public bool RemoteIsHidden { get; set; } = true;
        public bool IsFirefoxRemoteWindow(IntPtr hwnd, WebsiteWindow target) =>
            hwnd != IntPtr.Zero && hwnd == RemoteWindow && RemoteIsHidden && RemoteProcessId == target.ProcessId;
        public string? ResolveExecutable(string url) => ThrowOnResolve
            ? throw new InvalidOperationException("Association query failed")
            : Executable;
        public IReadOnlyList<WebsiteWindow> FindWindows(string executable)
        {
            Check(executable == Executable, "Focus discovery uses only the exact associated executable");
            OnFind?.Invoke();
            return Windows.ToArray();
        }
        public bool GrantForeground(uint processId) { Grants.Add(processId); return true; }
        public bool Activate(IntPtr source, WebsiteWindow target)
        {
            Check(source == Foreground, "Activation is attempted only while the initiating window owns foreground");
            if (ThrowOnActivate) throw new InvalidOperationException("Activation failed");
            OnActivate?.Invoke();
            Activations.Add(target);
            if (ActivationAllowed) Foreground = target.Handle;
            return ActivationAllowed;
        }
    }

    private sealed class TestFaviconHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _requests = new();
        internal string[] Requests => _requests.ToArray();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue(request.RequestUri!.AbsoluteUri);
            return send(request, cancellationToken);
        }
    }

    private static void CheckFilterOpenWith(string root)
    {
        var directory = Path.Combine(root, "filter-mode-repository");
        var git = Path.Combine(directory, ".git");
        Directory.CreateDirectory(Path.Combine(git, "objects"));
        Directory.CreateDirectory(Path.Combine(git, "refs"));
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        var otherFolder = Path.Combine(root, "filter-mode-other");
        Directory.CreateDirectory(otherFolder);
        var file = Path.Combine(root, "filter-mode.txt");
        File.WriteAllText(file, "");
        var otherFile = Path.Combine(root, "filter-mode-other.txt");
        File.WriteAllText(otherFile, "");
        var settingsStore = new SettingsStore(Path.Combine(root, "filter-mode-settings.json"));
        var programPaths = new Dictionary<LaunchMode, string>();
        foreach (var mode in new[] { LaunchMode.TotalCommander, LaunchMode.GitExtensions,
            LaunchMode.NotepadPlusPlus, LaunchMode.Firefox, LaunchMode.VisualStudio })
        {
            var program = Path.Combine(root, $"filter-mode-{mode}.exe");
            File.WriteAllText(program, "Fixture; never executed.");
            programPaths.Add(mode, program);
        }
        settingsStore.Save(new LauncherSettings { ProgramPaths = programPaths });
        var store = new ShortcutStore(Path.Combine(root, "filter-mode.db"));
        var model = new MainViewModel(store, settingsStore);
        var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Repositories");
        model.SaveGroup(group);
        var folder = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Match repository", "", directory, group.Id,
            PreferredMode: LaunchMode.TotalCommander);
        var other = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Other folder", "", otherFolder, null,
            PreferredMode: LaunchMode.PowerShell);
        model.SaveShortcut(folder);
        model.SaveShortcut(other);
        var fileEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Match file", "", file, null,
            PreferredMode: LaunchMode.NotepadPlusPlus);
        var otherFileEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Other file", "", otherFile, null,
            PreferredMode: LaunchMode.VisualStudio);
        model.SaveShortcut(fileEntry);
        model.SaveShortcut(otherFileEntry);

        var launches = new List<LaunchPlan>();
        using var window = new MainWindow(model, launch: plan => { launches.Add(plan); return false; })
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        window.Show();
        var filter = (TextBox)window.FindName("FilterBox");
        var list = (ListBox)window.FindName("LibraryList");
        var resolver = new WindowsLauncher(() => model.Settings);
        var planner = new LaunchPlanner(resolver);

        void CheckPlan(Shortcut entry, LaunchMode mode, bool elevated, string message)
        {
            var before = launches.Count;
            var expected = planner.Create(entry, mode, elevated);
            Check(window.TryHandleLaunchShortcut(Key.Enter, elevated ? ModifierKeys.Shift : ModifierKeys.None, false, filter) &&
                  launches.Count == before + 1 && launches[^1].FileName == expected.FileName &&
                  launches[^1].Arguments.SequenceEqual(expected.Arguments) &&
                  launches[^1].WorkingDirectory == expected.WorkingDirectory &&
                  launches[^1].Elevated == expected.Elevated && launches[^1].RawArguments == expected.RawArguments,
                  message);
        }

        void Query(string value)
        {
            filter.Text = value;
            PumpBindings();
            window.TryFocusFilter(Key.F3, ModifierKeys.None);
            Check(model.Filter == value && model.SelectedEntry is null &&
                  ReferenceEquals(FocusManager.GetFocusedElement(window), filter),
                  $"Filter query '{value}' does not select a shortcut");
        }

        Query("Match repository");
        Check(model.CurrentMode == LaunchMode.TotalCommander &&
              ((RadioButton)window.FindName("FolderCommanderRadio")).IsChecked == true,
              "Without selection the folder toolbar reflects the first result's saved preference");
        CheckPlan(folder, LaunchMode.TotalCommander, false, "Enter without an override uses the first folder's saved mode");
        var folderModes = LaunchModes.Available(ShortcutKind.Folders);
        for (var i = 0; i < folderModes.Count; i++)
        {
            var mode = folderModes[i];
            Check(window.TrySelectMode((Key)((int)Key.D1 + i), ModifierKeys.Alt) && model.CurrentMode == mode,
                  $"Alt+{i + 1} selects {mode} without a folder selection");
            CheckPlan(folder, mode, false, $"Enter from filter uses the chosen folder mode {mode}");
            CheckPlan(folder, mode, true, $"Shift+Enter from filter uses the chosen folder mode {mode}");
        }
        Check(launches[^1].FileName == programPaths[LaunchMode.GitExtensions] &&
              launches[^1].Arguments.SequenceEqual(new[] { "browse", directory }) &&
              launches[^1].Elevated, "Alt+5 followed by Shift+Enter opens the actual Git repository in Git Extensions");
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == group.Id);
        PumpBindings();
        Check(window.TrySelectMode(Key.NumPad5, ModifierKeys.Alt), "Alt+numpad also overrides the fallback target");
        CheckPlan(folder, LaunchMode.GitExtensions, false, "A selected group header still uses the first shortcut and toolbar mode");
        Query("Other folder");
        Check(model.CurrentMode == LaunchMode.PowerShell, "Changing the target restores its saved mode instead of a stale override");
        CheckPlan(other, LaunchMode.PowerShell, false, "A different matching folder uses its own preference");
        Query("Match");
        model.SelectedTab = 1;
        PumpBindings();
        Check(model.Filter == "Match" && model.SelectedEntry is null &&
              model.CurrentMode == LaunchMode.NotepadPlusPlus &&
              ((RadioButton)window.FindName("FileNotepadRadio")).IsChecked == true,
              "Switching tabs keeps the shared query and updates Open with to the new fallback target");
        CheckPlan(fileEntry, LaunchMode.NotepadPlusPlus, false, "First visible file keeps its saved preference");
        var fileModes = LaunchModes.Available(ShortcutKind.Files);
        for (var i = 0; i < fileModes.Count; i++)
        {
            var mode = fileModes[i];
            Check(window.TrySelectMode((Key)((int)Key.D1 + i), ModifierKeys.Alt) && model.CurrentMode == mode,
                  $"Alt+{i + 1} selects {mode} without a file selection");
            CheckPlan(fileEntry, mode, false, $"Enter from filter uses the chosen file mode {mode}");
            // Elevating Default depends on the machine's file association;
            // other modes have explicit, isolated executable fixtures.
            if (mode != LaunchMode.Default)
                CheckPlan(fileEntry, mode, true, $"Shift+Enter from filter uses the chosen file mode {mode}");
        }
        var radio = (RadioButton)window.FindName("FileFirefoxRadio");
        radio.SetCurrentValue(RadioButton.IsCheckedProperty, true);
        PumpBindings();
        CheckPlan(fileEntry, LaunchMode.Firefox, false, "Mouse radio override also applies to the implicit keyboard target");
        window.ToggleRecentOrder();
        PumpBindings();
        Check(model.CurrentMode == LaunchMode.Firefox, "Changing order preserves the override when the implicit target stays the same");
        CheckPlan(fileEntry, LaunchMode.Firefox, true, "Recent order honors the toolbar override");
        Query("file");
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == otherFileEntry.Id);
        PumpBindings();
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        window.TrySelectMode(Key.D2, ModifierKeys.Alt);
        CheckPlan(otherFileEntry, LaunchMode.NotepadPlusPlus, false, "Selected non-first file takes priority and uses the override");
        CheckPlan(otherFileEntry, LaunchMode.NotepadPlusPlus, true, "Selected non-first file also uses the elevated override");
        Query("no matching entry");
        var count = launches.Count;
        Check(window.TrySelectMode(Key.D3, ModifierKeys.Alt) &&
              window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter) &&
              !window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, list) &&
              launches.Count == count, "An opening mode does not turn an empty filter into a launch");
        var saved = store.Load().Shortcuts;
        Check(saved.Single(x => x.Id == folder.Id).PreferredMode == LaunchMode.TotalCommander &&
              saved.Single(x => x.Id == fileEntry.Id).PreferredMode == LaunchMode.NotepadPlusPlus &&
              saved.Single(x => x.Id == otherFileEntry.Id).PreferredMode == LaunchMode.VisualStudio,
              "All toolbar overrides are temporary and do not modify stored shortcut preferences");
        window.Hide();
    }

    private static void CheckGitFetch(string root)
    {
        var directory = Path.Combine(root, "fetch repository");
        var git = Path.Combine(directory, ".git");
        Directory.CreateDirectory(Path.Combine(git, "objects"));
        Directory.CreateDirectory(Path.Combine(git, "refs"));
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        var nested = Directory.CreateDirectory(Path.Combine(directory, "nested")).FullName;
        var ordinary = Directory.CreateDirectory(Path.Combine(root, "fetch ordinary")).FullName;
        var executable = Path.Combine(root, "fetch-gitextensions.exe");
        File.WriteAllText(executable, "Fixture; never executed.");
        var settings = new SettingsStore(Path.Combine(root, "fetch-settings.json"));
        settings.Save(new LauncherSettings { ProgramPaths = new() { [LaunchMode.GitExtensions] = executable } });
        var store = new ShortcutStore(Path.Combine(root, "fetch.db"));
        var model = new MainViewModel(store, settings);
        var first = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Fetch repo", "", nested, null, PreferredMode: LaunchMode.GitExtensions);
        var second = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Other repo", "", directory, null, PreferredMode: LaunchMode.GitExtensions);
        var plain = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Ordinary folder", "", ordinary, null, PreferredMode: LaunchMode.GitExtensions);
        model.SaveShortcut(first);
        model.SaveShortcut(second);
        model.SaveShortcut(plain);

        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var launches = new List<LaunchPlan>();
        var errors = new List<string>();
        var fetches = 0;
        var fail = false;
        var acceptsLaunch = false;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? fetchedRoot = null;
        using var window = new MainWindow(model,
            launch: plan =>
            {
                Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
                      System.Windows.Application.Current.Dispatcher.CheckAccess(),
                      "Git Extensions launches on the WPF dispatcher");
                launches.Add(plan);
                events.Enqueue("open");
                return acceptsLaunch;
            },
            fetchGit: async (repository, token) =>
            {
                fetchedRoot = repository;
                Interlocked.Increment(ref fetches);
                events.Enqueue("fetch");
                await gate.Task.WaitAsync(token);
                if (fail) throw new InvalidOperationException("Controlled Git fetch failure");
                events.Enqueue("fetched");
            },
            showError: errors.Add)
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        window.Show();
        var radio = (RadioButton)window.FindName("FolderGitExtensionsRadio");
        var check = (CheckBox)window.FindName("GitFetchCheckBox");
        var filter = (TextBox)window.FindName("FilterBox");
        var overlay = (Grid)window.FindName("RecentBusyOverlay");
        var progress = (ProgressBar)window.FindName("RecentBusyProgress");
        var message = (TextBlock)window.FindName("BusyMessage");
        void Select(Shortcut entry)
        {
            model.SelectedRow = model.VisibleRows.Single(row => row.Id == entry.Id);
            PumpBindings();
        }
        void DoubleClickRadio()
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent };
            radio.RaiseEvent(args);
            PumpBindings();
        }
        void AssertChecked(bool expected, string description)
        {
            PumpBindings();
            Check(model.FetchBeforeOpen == expected && check.IsChecked == expected, description);
        }

        Select(first);
        Check(check.Visibility == Visibility.Visible && !model.FetchBeforeOpen &&
              radio.IsChecked == true, "Fetch appears unchecked for the saved Git Extensions mode");
        window.TrySelectMode(Key.D1, ModifierKeys.Alt);
        PumpBindings();
        Check(check.Visibility == Visibility.Collapsed && !model.FetchBeforeOpen,
              "Fetch is hidden in other opening modes");
        Check(window.TrySelectMode(Key.D5, ModifierKeys.Alt), "First Alt+5 selects Git Extensions");
        AssertChecked(false, "First Alt+5 alone does not enable Fetch");
        window.TrySelectMode(Key.D5, ModifierKeys.Alt, isRepeat: true);
        AssertChecked(false, "Keyboard auto-repeat does not enable Fetch");
        Check(window.TrySelectMode(Key.D5, ModifierKeys.Alt), "Repeated Alt+5 selects Fetch");
        AssertChecked(true, "A second Alt+5 checks Fetch");
        window.TrySelectMode(Key.NumPad5, ModifierKeys.Alt);
        AssertChecked(true, "Repeated numeric-keypad Alt+5 keeps Fetch checked rather than toggling it off");
        Check(fetches == 0 && launches.Count == 0, "Changing the toolbar never starts fetching or launching");
        Select(second);
        AssertChecked(false, "Selecting a different shortcut with the same Git Extensions preference clears Fetch");
        DoubleClickRadio();
        AssertChecked(true, "Double-clicking the Git Extensions radio enables Fetch through the real WPF event");
        Select(first);
        AssertChecked(false, "Returning to the original shortcut does not restore a Fetch preference");
        check.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        AssertChecked(true, "Manual checkbox editing updates the model");
        window.TrySelectMode(Key.D3, ModifierKeys.Alt);
        AssertChecked(false, "Changing the opening mode clears Fetch");
        Check(check.Visibility == Visibility.Collapsed, "Fetch is hidden after changing the mode");
        DoubleClickRadio();
        AssertChecked(true, "Double-clicking an inactive Git Extensions radio selects it and enables Fetch");
        model.Filter = "Fetch repo";
        PumpBindings();
        AssertChecked(false, "Changing the filter clears the temporary Fetch choice");
        Check(model.SelectedEntry is null && check.Visibility == Visibility.Visible &&
              model.ResolveKeyboardTarget(true)?.Id == first.Id, "An implicit filtered Git Extensions target exposes Fetch");
        window.TrySelectMode(Key.D5, ModifierKeys.Alt);
        AssertChecked(true, "Alt+5 enables Fetch for the implicit first result");
        model.SelectedTab = 1;
        PumpBindings();
        Check(!model.FetchBeforeOpen && check.Visibility == Visibility.Collapsed,
              "Changing tabs clears and hides Fetch");
        model.SelectedTab = 0;
        PumpBindings();
        AssertChecked(false, "Returning to Folders does not restore Fetch");
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        window.TrySelectMode(Key.D5, ModifierKeys.Alt);
        AssertChecked(true, "The implicit filtered result can be armed again");

        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter) &&
              window.IsFetchingGit && overlay.Visibility == Visibility.Visible && progress.IsIndeterminate &&
              message.Text == "Fetching Git repository…",
              "An elevated Git Extensions request starts a nonblocking fetch and busy overlay");
        PumpUntil(() => Volatile.Read(ref fetches) == 1);
        Check(fetchedRoot == directory && launches.Count == 0 &&
              events.ToArray().SequenceEqual(new[] { "fetch" }), "Fetch uses the repository root, not its nested shortcut path, before any launch");
        window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.Shift, false, filter);
        window.ActivateClickedShortcut(first, MouseButton.Left, ModifierKeys.None);
        Check(fetches == 1 && launches.Count == 0, "Duplicate keyboard and mouse launches are suppressed while fetching");
        gate.TrySetResult(true);
        PumpUntil(() => !window.IsFetchingGit);
        Check(events.ToArray().SequenceEqual(new[] { "fetch", "fetched", "open" }) && launches.Count == 1,
              "Fetch completion precedes exactly one launch");
        Check(launches[0].FileName == executable && launches[0].Elevated &&
              launches[0].GitRepositoryRoot == directory &&
              launches[0].Arguments.SequenceEqual(new[] { "browse", directory }),
              "The requested elevated Git Extensions launch keeps the captured repository plan");
        Check(overlay.Visibility == Visibility.Collapsed && !progress.IsIndeterminate &&
              store.Load().Shortcuts.Single(x => x.Id == first.Id).LastLaunchUtcTicks is null,
              "A rejected fetched launch closes the overlay without updating history");

        fail = true;
        gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.TrySetResult(true);
        window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter);
        PumpUntil(() => !window.IsFetchingGit);
        Check(fetches == 2 && launches.Count == 1 && errors.Count == 1 &&
              errors[0].Contains("Controlled Git fetch failure") && window.IsVisible &&
              model.FetchBeforeOpen && overlay.Visibility == Visibility.Collapsed,
              "A failed fetch leaves the launcher visible and offers opening without Fetch");
        fail = false;
        check.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        PumpBindings();
        window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter);
        Check(fetches == 2 && launches.Count == 2 && !launches[^1].Elevated,
              "Unchecked Fetch preserves the immediate launch path");

        model.Filter = "";
        PumpBindings();
        Select(plain);
        window.TrySelectMode(Key.D5, ModifierKeys.Alt);
        window.ActivateClickedShortcut(plain, MouseButton.Left, ModifierKeys.None);
        Check(fetches == 2 && launches.Count == 3 && launches[^1].GitRepositoryRoot is null &&
              launches[^1].FileName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase),
              "A non-repository uses Explorer without fetching even when Fetch is checked");
        Select(second);
        window.TrySelectMode(Key.D5, ModifierKeys.Alt);
        gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.ActivateClickedShortcut(second, MouseButton.Right, ModifierKeys.None);
        PumpUntil(() => Volatile.Read(ref fetches) == 3);
        window.Hide();
        window.Show();
        PumpUntil(() => !window.IsFetchingGit);
        Check(launches.Count == 3 && errors.Count == 1 && !model.FetchBeforeOpen &&
              overlay.Visibility == Visibility.Collapsed,
              "Hiding cancels an active fetch and prevents a stale launch after reopening");

        Select(second);
        DoubleClickRadio();
        gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        acceptsLaunch = true;
        window.ActivateClickedShortcut(second, MouseButton.Left, ModifierKeys.None);
        PumpUntil(() => Volatile.Read(ref fetches) == 4);
        Check(window.IsVisible && launches.Count == 3, "Double-click launch also waits for Fetch");
        gate.TrySetResult(true);
        PumpUntil(() => !window.IsFetchingGit);
        Check(launches.Count == 4 && !window.IsVisible && !model.FetchBeforeOpen &&
              store.Load().Shortcuts.Single(x => x.Id == second.Id).LastLaunchUtcTicks is not null,
              "Successful fetched launch hides the launcher, clears Fetch and updates history");
        Check(store.Load().Shortcuts.All(x => x.PreferredMode == LaunchMode.GitExtensions),
              "Fetch does not change saved shortcut modes");
    }

    private static void CheckGitFetchProcess(string root)
    {
        var repo = Path.Combine(root, "git process repository");
        var plan = GitFetchService.CreateStartInfo(@"C:\Program Files\Git\cmd\git.exe", repo);
        Check(plan.WorkingDirectory == repo && !plan.UseShellExecute && plan.CreateNoWindow &&
              plan.ArgumentList.SequenceEqual(new[] { "-C", repo, "fetch" }) &&
              plan.RedirectStandardOutput && plan.RedirectStandardError && plan.RedirectStandardInput &&
              plan.Environment["GIT_TERMINAL_PROMPT"] == "0" &&
              !plan.Environment.ContainsKey("GIT_DIR") && !plan.Environment.ContainsKey("GIT_WORK_TREE"),
              "Git fetch uses separate arguments, no shell or interactive terminal, and the selected repository");
        string git;
        try { git = GitFetchService.ResolveGitExecutable(); }
        catch (FileNotFoundException)
        {
            Console.WriteLine("SKIP: Git for Windows is not installed; process integration test requires git.exe");
            return;
        }
        var remote = Directory.CreateDirectory(Path.Combine(root, "fetch-local-remote.git")).FullName;
        var writer = Directory.CreateDirectory(Path.Combine(root, "fetch-local-writer")).FullName;
        Directory.CreateDirectory(repo);
        string Run(string workingDirectory, params string[] arguments)
        {
            var info = GitFetchService.CreateStartInfo(git, workingDirectory);
            info.ArgumentList.Clear();
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(info)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000))
            {
                process.Kill(entireProcessTree: true);
                throw new Exception("Local Git test exceeded deadline.");
            }
            var result = output.GetAwaiter().GetResult().Trim();
            var details = error.GetAwaiter().GetResult();
            if (process.ExitCode != 0) throw new Exception("Local Git fixture failed: " + details);
            return result;
        }
        try
        {
            Run(remote, "init", "--bare", "--initial-branch=main");
            Run(writer, "init", "--initial-branch=main");
            Run(writer, "-c", "user.name=Smoke test", "-c", "user.email=smoke@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "--allow-empty", "-m", "initial");
            Run(writer, "remote", "add", "origin", remote);
            Run(writer, "push", "-u", "origin", "main");
            Run(repo, "clone", remote, ".");
            var initial = Run(repo, "rev-parse", "HEAD");
            Run(writer, "-c", "user.name=Smoke test", "-c", "user.email=smoke@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "--allow-empty", "-m", "next");
            Run(writer, "push", "origin", "main");
            var next = Run(writer, "rev-parse", "HEAD");
            GitFetchService.FetchAsync(repo, CancellationToken.None).GetAwaiter().GetResult();
            Check(initial != next && Run(repo, "rev-parse", "refs/remotes/origin/main") == next &&
                  Run(repo, "rev-parse", "HEAD") == initial && Run(repo, "status", "--porcelain") == "",
                  "Real git fetch updates remote-tracking refs from a local remote without changing HEAD or the working tree");
            Run(repo, "remote", "set-url", "origin", Path.Combine(root, "missing-local-remote.git"));
            var failed = false;
            try { GitFetchService.FetchAsync(repo, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { failed = ex.Message.Contains("Git fetch failed (exit code"); }
            Check(failed, "A real Git process failure is reported rather than silently treated as success");
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            var cancelled = false;
            try { GitFetchService.FetchAsync(repo, cancel.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "A cancelled fetch request does not start Git");
        }
        finally
        {
            // Git for Windows marks loose objects read-only. Clear that
            // attribute only inside these isolated test repositories so the
            // suite's existing temporary-directory cleanup can succeed.
            foreach (var directory in new[] { remote, writer, repo })
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                    if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }
    }

    private static void CheckFilterRecentShortcut(string root)
    {
        var executable = Path.Combine(root, "filter-recent.exe");
        File.WriteAllText(executable, "");
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "filter-recent.db")),
            new SettingsStore(Path.Combine(root, "filter-recent-settings.json")));
        var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Recent group");
        model.SaveGroup(group);
        var first = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Match first app", "", executable, group.Id);
        var second = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Match second app", "", executable, group.Id);
        var hiddenGroup = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Collapsed");
        var hidden = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Hidden app", "", executable, hiddenGroup.Id);
        model.SaveShortcut(first);
        model.SaveShortcut(second);
        model.SaveGroup(hiddenGroup);
        model.SaveShortcut(hidden);
        model.SelectedTab = 3;
        model.ToggleGroup(hiddenGroup.Id);
        // Keep the hidden group before the actual shortcut cards.
        model.MoveSelected(-1);
        model.MoveSelected(-1);
        var queried = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        using var window = new MainWindow(model, launch: _ => throw new InvalidOperationException("Unexpected launch"),
            recentDocuments: entry =>
            {
                queried.Enqueue(entry.Id);
                return Array.Empty<RecentDocument>();
            }) { ShowActivated = false, Left = -10000, Top = -10000 };
        window.Show();
        var filter = (TextBox)window.FindName("FilterBox");
        var list = (ListBox)window.FindName("LibraryList");
        var count = 0;

        void QueryRecent(Guid expected, string message)
        {
            Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false, filter) && window.IsLoadingRecentFiles,
                  "Alt+Enter from the filter starts the Recent lookup");
            PumpUntil(() => !window.IsLoadingRecentFiles);
            Check(queried.Count == ++count && queried.Last() == expected && window.IsVisible &&
                  window.OwnedWindows.Count == 0, message);
        }

        model.SelectedRow = null;
        window.TryFocusFilter(Key.F3, ModifierKeys.None);
        QueryRecent(first.Id, "Alt+Enter with no selection skips collapsed descendants and group headers");
        model.Filter = "Match";
        PumpBindings();
        QueryRecent(first.Id, "Alt+Enter with no selection uses the first filtered application");
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == second.Id);
        PumpBindings();
        QueryRecent(second.Id, "Alt+Enter gives priority to the selected non-first application");
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == group.Id);
        QueryRecent(first.Id, "Alt+Enter from the filter skips a selected group header");
        model.SelectedRow = null;
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false, list) &&
              !window.IsLoadingRecentFiles && queried.Count == count,
              "Alt+Enter outside the filter requires a selected application");
        model.Filter = "no matches";
        PumpBindings();
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false, filter) &&
              !window.IsLoadingRecentFiles && queried.Count == count, "Alt+Enter with no matching applications does nothing");
        model.Filter = "Match";
        model.RecordLaunch(second.Id);
        model.ToggleRecentOrder();
        PumpBindings();
        Check(window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, true, filter) &&
              !window.IsLoadingRecentFiles && queried.Count == count,
              "Held Alt+Enter from the filter never repeats a Recent lookup");
        QueryRecent(second.Id, "Alt+Enter respects Recent order when no application is selected");
        Check(!window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt | ModifierKeys.Shift, false, filter) &&
              queried.Count == count, "Only exact Alt+Enter requests Recent files");
        model.SelectedTab = 2;
        PumpBindings();
        Check(!window.TryHandleRecentShortcut(Key.Enter, ModifierKeys.Alt, false, filter) && queried.Count == count,
              "Alt+Enter fallback remains exclusive to Applications");
        window.Hide();
    }

    private static void CheckWebsiteIconContrast(string root)
    {
        const int size = 32;
        var backing = Color.FromRgb(241, 244, 250);
        // Dark circular mark with an inner transparent cut-out connected
        // to the exterior, similar to the GitHub favicon.
        BitmapSource MakeIcon(Color color, bool opaque = false, double radius = 12)
        {
            var data = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = x - 15.5;
                var dy = y - 15.5;
                var circle = dx * dx + dy * dy <= radius * radius;
                var cutout = dx * dx + (y - 14) * (y - 14) <= 5 * 5 ||
                    (x >= 13 && x <= 18 && y >= 14);
                if (!opaque && (!circle || cutout)) continue;
                var i = (y * size + x) * 4;
                data[i] = color.B; data[i + 1] = color.G; data[i + 2] = color.R; data[i + 3] = 255;
            }
            var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, data, size * 4);
            bitmap.Freeze();
            return bitmap;
        }

        static Color Pixel(BitmapSource image, int x, int y)
        {
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        var original = MakeIcon(Color.FromRgb(24, 28, 33));
        var enhanced = WebsiteIconContrast.Create(original, backing);
        Check(enhanced.IsFrozen && !ReferenceEquals(enhanced, original) &&
              Pixel(enhanced, 15, 14) == backing && Pixel(enhanced, 15, 23) == backing &&
              Pixel(enhanced, 0, 0).A == 0 && Pixel(enhanced, 31, 31).A == 0,
              "Dark favicon fills internal transparent cut-outs, including an open notch, without an opaque square");
        Check(Pixel(enhanced, 9, 15) == Pixel(original, 9, 15) &&
              Pixel(original, 15, 14).A == 0 && Pixel(original, 15, 23).A == 0,
              "Backing preserves opaque brand pixels and the immutable original");
        // A circle occupying the complete source canvas reproduces the
        // clipped outline seen with real GitHub favicons.
        var full = MakeIcon(Color.FromRgb(24, 28, 33), radius: 16);
        var expanded = WebsiteIconContrast.Create(full, backing);
        var offset = (expanded.PixelWidth - full.PixelWidth) / 2;
        Check(offset > 0 && expanded.PixelHeight == full.PixelHeight + 2 * offset &&
              expanded.PixelWidth == full.PixelWidth + 2 * offset && expanded.IsFrozen,
              "Edge-touching dark favicon receives a symmetric transparent canvas");
        Check(Enumerable.Range(0, expanded.PixelWidth).All(x =>
                  Pixel(expanded, x, 0).A == 0 && Pixel(expanded, x, expanded.PixelHeight - 1).A == 0) &&
              Enumerable.Range(0, expanded.PixelHeight).All(y =>
                  Pixel(expanded, 0, y).A == 0 && Pixel(expanded, expanded.PixelWidth - 1, y).A == 0),
              "All four outside edges remain transparent instead of clipping the added rim");
        Check(Pixel(expanded, 15 + offset, offset - 1).A > 0 &&
              Pixel(expanded, offset - 1, 15 + offset).A > 0 &&
              Pixel(expanded, size + offset, 15 + offset).A > 0 &&
              Pixel(expanded, 15 + offset, size + offset).A > 0,
              "The rim extends beyond each original bitmap edge without cropping");
        Check(Enumerable.Range(0, size).All(y => Enumerable.Range(0, size).All(x =>
                  Pixel(full, x, y).A != 255 || Pixel(expanded, x + offset, y + offset) == Pixel(full, x, y))) &&
              Pixel(full, 0, 15).A == 255 && full.PixelWidth == size,
              "Padding preserves every original opaque pixel and leaves the source unchanged");
        Check(ReferenceEquals(WebsiteIconContrast.Create(full, Colors.Transparent), full),
              "Full-size light-theme icon remains unmodified");

        // A very narrow triangular mark used to produce unbounded miter
        // spikes at its acute tip even when a small padding was present.
        var triangleBytes = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var half = y / 12;
            for (var x = 15 - half; x <= 15 + half; x++)
                triangleBytes[(y * size + x) * 4 + 3] = 255;
        }
        var triangle = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, triangleBytes, size * 4);
        triangle.Freeze();
        var rounded = WebsiteIconContrast.Create(triangle, backing);
        var triangleOffset = (rounded.PixelWidth - size) / 2;
        Check(triangleOffset > 0 && Pixel(rounded, 15 + triangleOffset, triangleOffset - 1).A > 0 &&
              Enumerable.Range(0, rounded.PixelWidth).All(x =>
                  Pixel(rounded, x, 0).A == 0 && Pixel(rounded, x, rounded.PixelHeight - 1).A == 0) &&
              Enumerable.Range(0, rounded.PixelHeight).All(y =>
                  Pixel(rounded, 0, y).A == 0 && Pixel(rounded, rounded.PixelWidth - 1, y).A == 0),
              "Acute silhouettes have rounded rims rather than clipped miter spikes");

        var bright = MakeIcon(Colors.White);
        var opaque = MakeIcon(Colors.Black, opaque: true);
        Check(ReferenceEquals(WebsiteIconContrast.Create(bright, backing), bright) &&
              ReferenceEquals(WebsiteIconContrast.Create(opaque, backing), opaque) &&
              ReferenceEquals(WebsiteIconContrast.Create(original, Colors.Transparent), original),
              "Bright logos, opaque favicons and the light theme keep their original image");

        var converter = new WebsiteIconContrastConverter();
        var first = converter.Convert(new object[] { original, backing }, typeof(ImageSource), null!, CultureInfo.InvariantCulture);
        var second = converter.Convert(new object[] { original, backing }, typeof(ImageSource), null!, CultureInfo.InvariantCulture);
        Check(ReferenceEquals(first, second) &&
              ReferenceEquals(converter.Convert(new object[] { original, Colors.Transparent }, typeof(ImageSource), null!, CultureInfo.InvariantCulture), original),
              "Theme-specific variants are reused without changing the source bitmap");

        // Test the actual WPF card and dynamic theme resource, not merely
        // the pixel helper. No real network requests are needed.
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "favicon-theme.db")),
            new SettingsStore(Path.Combine(root, "favicon-theme-settings.json")));
        model.SelectedTab = 2;
        model.SaveShortcut(new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Dark website icon", "", "https://example.test/", null));
        using var window = new MainWindow(model, launch: _ => false)
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        ThemeManager.Apply(LauncherTheme.Light);
        window.Show();
        var row = model.VisibleRows.Single(x => x.IsShortcut);
        row.WebsiteIcon = original;
        window.UpdateLayout();
        PumpBindings();
        var list = (ListBox)window.FindName("LibraryList");
        Image CardImage() => VisualDescendants(list).OfType<Image>().Single(image => ReferenceEquals(image.DataContext, row));
        var cardImage = CardImage();
        Check(ReferenceEquals(cardImage.Source, original), "Light-theme website card displays original favicon");
        ThemeManager.Apply(LauncherTheme.Dark);
        PumpBindings();
        window.UpdateLayout();
        Check(CardImage().Source is BitmapSource displayed && Pixel(displayed, 15, 14) == backing &&
              Pixel(displayed, 0, 0).A == 0 && ReferenceEquals(row.WebsiteIcon, original),
              "Switching to dark theme updates existing favicon cards with silhouette backing");
        row.WebsiteIcon = full;
        PumpBindings();
        window.UpdateLayout();
        var paddedCard = CardImage();
        Check(paddedCard.Source is BitmapSource padded &&
              padded.PixelWidth == expanded.PixelWidth && padded.PixelHeight == expanded.PixelHeight &&
              Pixel(padded, 15 + offset, offset - 1).A > 0 &&
              paddedCard.ActualWidth == 32 && paddedCard.ActualHeight == 32 &&
              paddedCard.Stretch == Stretch.Uniform,
              "Real WPF card scales the complete expanded icon into the unchanged 32-DIP slot");
        ThemeManager.Apply(LauncherTheme.Light);
        PumpBindings();
        Check(ReferenceEquals(CardImage().Source, full),
              "Switching back to light theme restores the original without downloading again");
        row.WebsiteIcon = null;
        PumpBindings();
        Check(CardImage().Source is not null, "Missing website favicon still uses the existing shell fallback");
        ThemeManager.Apply(model.Settings.Theme);
    }

    private static void CheckWebsiteFavicons(string root)
    {
        static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(html, System.Text.Encoding.UTF8, "text/html")
        };
        static HttpResponseMessage Icon(byte[] data) => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(data)
        };
        static HttpResponseMessage Missing() => new(HttpStatusCode.NotFound);
        static byte[] Png(Color color, int size = 32)
        {
            var pixels = new byte[size * size * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255;
            }
            var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        var firstOrigin = WebsiteFaviconService.Origin("https://Icons.Example:443/private/page?token=secret#fragment")!;
        var sameOrigin = WebsiteFaviconService.Origin("https://icons.example/another/page")!;
        var otherOrigin = WebsiteFaviconService.Origin("https://icons.example:8443/path")!;
        Check(firstOrigin.AbsoluteUri == "https://icons.example/" && firstOrigin == sameOrigin &&
              firstOrigin != otherOrigin && WebsiteFaviconService.Origin("file:///C:/test") is null &&
              WebsiteFaviconService.Origin("https://user:pass@icons.example/") is null,
              "Favicon identity is the normalized HTTP(S) origin, never the saved page or credentials");

        var declared = WebsiteFaviconService.FindDeclaredIcons(new Uri("https://icons.example/home/index.html"),
            """
            <!-- <link rel="icon" href="/comment.png"> -->
            <script>const text = '<link rel="icon" href="/script.png">';</script>
            <LINK HREF='touch.png' REL='apple-touch-icon'>
            <link rel="shortcut icon" href="../icons/site.png?a=1&amp;b=2">
            <link rel=icon href=/second.ico>
            <link rel="icon" href="/vector.svg" type="image/svg+xml">
            <link rel="icon" href="file:///C:/bad.ico">
            <link rel="icon" href="http://icons.example/downgrade.ico">
            <link rel="icon" href="//cdn.example/site.png">
            """);
        Check(declared.Select(x => x.AbsoluteUri).SequenceEqual(new[]
        {
            "https://icons.example/icons/site.png?a=1&b=2", "https://icons.example/second.ico",
            "https://cdn.example/site.png", "https://icons.example/home/touch.png"
        }), "Discover relative, unquoted, entity-encoded and CDN raster icons; ignore comments, scripts, SVG and unsafe schemes");

        var red = Png(Colors.Red);
        var blue = Png(Colors.Blue, 256);
        var invalid = System.Text.Encoding.UTF8.GetBytes("<html>not an icon</html>");
        Check(WebsiteFaviconService.Decode(red) is { IsFrozen: true, PixelWidth: 32, PixelHeight: 32 } &&
              WebsiteFaviconService.Decode(blue) is { PixelWidth: 128, PixelHeight: 128 } &&
              WebsiteFaviconService.Decode(invalid) is null &&
              WebsiteFaviconService.Decode(new byte[WebsiteFaviconService.MaxIconBytes + 1]) is null,
              "Decode and freeze supported raster images at a bounded size; reject HTML and oversized responses");
        using (var ico = new MemoryStream())
        {
            System.Drawing.SystemIcons.Information.Save(ico);
            Check(WebsiteFaviconService.Decode(ico.ToArray()) is { IsFrozen: true },
                  "Decode standard Windows ICO files");
        }

        var directory = Path.Combine(root, "favicons");
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new TestFaviconHandler(async (request, token) =>
        {
            await gate.Task.WaitAsync(token).ConfigureAwait(false);
            return request.RequestUri!.AbsoluteUri switch
            {
                "https://icons.example/" => Html("<link rel='icon' href='/assets/custom.png'>"),
                "https://icons.example/assets/custom.png" => Icon(red),
                "https://fallback.example/" => Html("<link rel='icon' href='/broken.png'>"),
                "https://fallback.example/broken.png" => Icon(invalid),
                "https://fallback.example/favicon.ico" => Icon(blue),
                _ => Missing()
            };
        });
        using (var service = new WebsiteFaviconService(directory, handler))
        {
            var task = service.GetAsync(firstOrigin);
            Check(ReferenceEquals(task, service.GetAsync(sameOrigin)) && !task.IsCompleted,
                  "Duplicate origins share one asynchronous favicon request");
            gate.TrySetResult(true);
            var image = task.GetAwaiter().GetResult();
            Check(image is { IsFrozen: true } && File.Exists(service.CachePath(firstOrigin)) &&
                  handler.Requests.SequenceEqual(new[] { "https://icons.example/", "https://icons.example/assets/custom.png" }),
                  "Fetch declared favicon directly without sending the saved URL, then cache its decoded PNG");
            var fallback = service.GetAsync(new Uri("https://fallback.example/")).GetAwaiter().GetResult();
            Check(fallback is { PixelWidth: 128 } &&
                  handler.Requests.Contains("https://fallback.example/favicon.ico"),
                  "An invalid declared image falls back to favicon.ico");
            var missing = new Uri("https://missing.example/");
            Check(service.GetAsync(missing).GetAwaiter().GetResult() is null,
                  "Unavailable icon leaves the generic fallback");
            var count = handler.Requests.Length;
            Check(service.GetAsync(missing).GetAwaiter().GetResult() is null && handler.Requests.Length == count,
                  "A failed lookup is negatively cached during the session");
        }
        var offline = new TestFaviconHandler((_, _) => Task.FromResult(Missing()));
        using (var cached = new WebsiteFaviconService(directory, offline))
        {
            Check(cached.GetAsync(firstOrigin).GetAwaiter().GetResult() is { IsFrozen: true } &&
                  offline.Requests.Length == 0, "A fresh favicon is loaded from disk without network on restart");
        }
        offline = new TestFaviconHandler((_, _) => Task.FromResult(Missing()));
        using (var stale = new WebsiteFaviconService(directory, offline))
        {
            File.SetLastWriteTimeUtc(stale.CachePath(firstOrigin), DateTime.UtcNow.AddDays(-8));
            Check(stale.GetAsync(firstOrigin).GetAwaiter().GetResult() is { IsFrozen: true } &&
                  offline.Requests.Length > 0, "Keep a stale cached icon if refreshing it fails");
        }

        var uiGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uiHandler = new TestFaviconHandler(async (request, token) =>
        {
            await uiGate.Task.WaitAsync(token).ConfigureAwait(false);
            return request.RequestUri!.AbsoluteUri switch
            {
                "https://old.example/" => Html("<link rel='icon' href='/old.png'>"),
                "https://old.example/old.png" => Icon(red),
                "https://new.example/" => Html("<link rel='icon' href='/new.png'>"),
                "https://new.example/new.png" => Icon(blue),
                _ => Missing()
            };
        });
        var icons = new WebsiteFaviconService(Path.Combine(root, "favicon-ui-cache"), uiHandler);
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "favicon-ui.db")),
            new SettingsStore(Path.Combine(root, "favicon-ui-settings.json")));
        var original = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "First website", "", "https://old.example/a", null);
        var second = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Second website", "", "https://new.example/b", null);
        model.SaveShortcut(original);
        model.SaveShortcut(second);
        using var window = new MainWindow(model, launch: _ => false, favicons: icons)
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        window.Show();
        Check(uiHandler.Requests.Length == 0, "Do not request website icons while another tab is shown");
        model.SelectedTab = 2;
        PumpBindings();
        window.UpdateLayout();
        var list = (ListBox)window.FindName("LibraryList");
        Check(model.VisibleRows.All(row => row.WebsiteIcon is null) &&
              VisualDescendants(list).OfType<Image>().Any(image => image.Source is not null),
              "Cards display their existing generic icons while asynchronous downloads are pending");

        // Change target and reconstruct rows while the original request is
        // still in flight. Its completion must not overwrite the edited row.
        model.SaveShortcut(original with { Target = "https://new.example/edited" });
        model.Filter = "First";
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == original.Id);
        uiGate.TrySetResult(true);
        PumpUntil(() => model.VisibleRows.Single(row => row.Id == original.Id).WebsiteIcon is BitmapSource);
        var selectedIcon = (BitmapSource)model.VisibleRows.Single(row => row.Id == original.Id).WebsiteIcon!;
        Check(selectedIcon.PixelWidth == 128 && model.SelectedEntry?.Id == original.Id,
              "Edited URL receives only its new origin's favicon and retains selection");
        model.Filter = "";
        PumpUntil(() => model.VisibleRows.Where(row => row.IsShortcut).All(row => row.WebsiteIcon is BitmapSource));
        window.UpdateLayout();
        PumpBindings();
        Check(model.VisibleRows.Where(row => row.IsShortcut).All(row => ReferenceEquals(row.WebsiteIcon, selectedIcon)) &&
              VisualDescendants(list).OfType<Image>().Any(image => ReferenceEquals(image.Source, selectedIcon)),
              "Recreated cards share the same favicon and the real WPF image binding updates");
        model.ToggleRecentOrder();
        PumpUntil(() => model.VisibleRows.Where(row => row.IsShortcut).All(row => row.WebsiteIcon is BitmapSource));
        Check(model.VisibleRows.Where(row => row.IsShortcut).All(row => ReferenceEquals(row.WebsiteIcon, selectedIcon)),
              "Recent order preserves cached favicon display");
    }

    private static void CheckWebsiteFocusPolicy()
    {
        var source = new IntPtr(101);
        var unrelated = new IntPtr(102);
        var minimized = new WebsiteWindow(new IntPtr(201), 10, true);
        var visible = new WebsiteWindow(new IntPtr(202), 20, false);
        var api = new TestWebsiteFocusApi { Foreground = source };
        var service = new WebsiteForegroundHandoff(api);
        var logs = new List<string>();
        api.Windows.Add(minimized);
        api.Windows.Add(visible);
        var complete = service.Prepare(source, "https://example.com/", logs.Add);
        Check(complete is not null && api.Grants.SequenceEqual(new uint[] { 20 }) && api.Activations.Count == 0,
              "Before Shell, grant the exact existing browser process permission without prematurely activating");
        complete!();
        Check(api.Activations.SequenceEqual(new[] { visible }) && api.Foreground == visible.Handle,
              "After acceptance the verified visible browser is explicitly activated");

        api.Foreground = source;
        complete = service.Prepare(source, "https://example.com/", logs.Add);
        api.Foreground = unrelated;
        complete!();
        Check(api.Activations.Count == 1, "Do not override a foreground change during ShellExecute");
        api.Foreground = source;
        complete = service.Prepare(source, "https://example.com/", logs.Add);
        api.Foreground = visible.Handle;
        complete!();
        Check(api.Activations.Count == 1, "Do not activate a browser again when Shell has already transferred foreground");

        api.Foreground = source;
        api.Windows.Clear();
        complete = service.Prepare(source, "https://example.com/", logs.Add);
        api.Windows.Add(minimized);
        complete!();
        Check(api.Activations.Count == 2 && api.Activations[^1] == minimized,
              "Discover newly created windows after Shell and request restore of minimized browser windows");

        api.Foreground = source;
        api.Windows.Clear();
        complete = service.Prepare(source, "https://example.com/", logs.Add);
        complete!();
        Check(api.Activations.Count == 2, "A cold start with no window yet never guesses another target");
        api.Foreground = unrelated;
        Check(service.Prepare(source, "https://example.com/", logs.Add) is null,
              "A background launcher cannot request browser foreground");
        api.Foreground = source;
        api.Executable = null;
        Check(service.Prepare(source, "https://example.com/", logs.Add) is null,
              "An unresolved or broker-only association leaves activation to Shell");
        api.Executable = @"C:\Browser\browser.exe";
        api.Windows.Add(visible);
        api.OnFind = () => api.Foreground = unrelated;
        var grantCount = api.Grants.Count;
        Check(service.Prepare(source, "https://example.com/", logs.Add) is null && api.Grants.Count == grantCount,
              "Recheck foreground before granting activation rights");
        api.OnFind = null;
        api.Foreground = source;
        complete = service.Prepare(source, "https://example.com/", logs.Add);
        api.OnFind = () => api.Foreground = unrelated;
        complete!();
        Check(api.Activations.Count == 2, "Recheck foreground after refreshing the browser candidates");
        Check(logs.All(line => !line.Contains("https://", StringComparison.Ordinal)),
              "Focus diagnostics contain no website URLs");
    }

    private static void CheckFirefoxRemoteFocusRecovery()
    {
        var source = new IntPtr(101);
        var visible = new WebsiteWindow(new IntPtr(202), 20, false);
        var remote = new IntPtr(303);
        var other = new IntPtr(404);
        var api = new TestWebsiteFocusApi
        {
            Executable = @"C:\Browser\firefox.exe", Foreground = source,
            RemoteWindow = remote, RemoteProcessId = visible.ProcessId
        };
        api.Windows.Add(visible);
        var service = new WebsiteForegroundHandoff(api);
        var logs = new List<string>();

        FirefoxRemoteFocusRecovery Arm()
        {
            api.Foreground = source;
            FirefoxRemoteFocusRecovery? recovery = null;
            var complete = service.Prepare(source, "https://example.com/", logs.Add, value => recovery = value);
            Check(complete is not null && recovery is not null,
                  "Only the uniquely identified Firefox window arms remoting recovery");
            complete!();
            Check(api.Foreground == visible.Handle, "Initial Firefox handoff activates the visible browser");
            api.Activations.Clear();
            return recovery!;
        }

        var watch = Arm();
        Check(watch.Observe(0) && api.Activations.Count == 0,
              "A correctly focused Firefox window is left untouched");
        api.Foreground = remote;
        Check(watch.Observe(373) && watch.Observe(500) && api.Activations.Count == 0,
              "Allow Firefox's remoting window time to return focus on its own");
        Check(!watch.Observe(600) && api.Activations.SequenceEqual(new[] { visible }) &&
              api.Foreground == visible.Handle,
              "A persistently focused hidden Firefox RemoteWindow triggers one activation of the original visible window");
        api.Foreground = remote;
        Check(!watch.Observe(800) && api.Activations.Count == 1,
              "Never repeatedly reactivate a browser after the one permitted recovery");

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.Foreground = visible.Handle;
        Check(watch.Observe(600) && api.Activations.Count == 0,
              "Normal Firefox remoting completion does not trigger a recovery");

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.Foreground = other;
        Check(!watch.Observe(600) && api.Activations.Count == 0, "Switching to another application permanently cancels recovery");
        api.Foreground = remote;
        Check(!watch.Observe(800) && api.Activations.Count == 0, "A cancelled recovery cannot resume");

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.Windows.Add(new WebsiteWindow(new IntPtr(205), 20, false));
        Check(!watch.Observe(600) && api.Activations.Count == 0,
              "An ambiguous Firefox window selection is not activated");
        api.Windows.RemoveAt(1);

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.Windows[0] = visible with { ProcessId = 99 };
        Check(!watch.Observe(600) && api.Activations.Count == 0, "A changed process identity rejects the previous target");
        api.Windows[0] = visible;

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.OnFind = () => api.Foreground = other;
        Check(!watch.Observe(600) && api.Activations.Count == 0, "Revalidate the foreground after candidate discovery");
        api.OnFind = null;

        watch = Arm();
        api.Foreground = remote;
        api.RemoteProcessId = 99;
        Check(!watch.Observe(373) && api.Activations.Count == 0,
              "A similarly named remote window from a different process is ignored");
        api.RemoteProcessId = visible.ProcessId;

        watch = Arm();
        api.Foreground = remote;
        api.RemoteIsHidden = false;
        Check(!watch.Observe(373) && api.Activations.Count == 0,
              "A visible window is never treated as the hidden Firefox IPC window");
        api.RemoteIsHidden = true;

        watch = Arm();
        api.Foreground = remote;
        watch.Observe(373);
        api.ActivationAllowed = false;
        Check(!watch.Observe(600) && !watch.Observe(900) && api.Activations.Count == 1 &&
              api.Foreground == remote, "Respect a denied Windows activation without retrying");
        api.ActivationAllowed = true;

        watch = Arm();
        api.Foreground = remote;
        Check(!watch.Observe(3000) && api.Activations.Count == 0, "Recovery expires after three seconds");

        api.Foreground = source;
        api.Windows.Add(new WebsiteWindow(new IntPtr(206), 20, false));
        FirefoxRemoteFocusRecovery? ambiguous = null;
        service.Prepare(source, "https://example.com/", logs.Add, value => ambiguous = value);
        Check(ambiguous is null, "Multiple existing Firefox windows do not arm recovery");
        api.Windows.RemoveAt(1);
        api.Executable = @"C:\Browser\chrome.exe";
        service.Prepare(source, "https://example.com/", logs.Add, value => ambiguous = value);
        Check(ambiguous is null, "Other browsers do not arm Firefox-specific recovery");

        var remoteClass = @"Mozilla_firefox_C:\Users\Example\profile_RemoteWindow";
        Check(NativeWebsiteFocusApi.IsFirefoxRemoteClass(remoteClass) &&
              !NativeWebsiteFocusApi.IsFirefoxRemoteClass("MozillaWindowClass") &&
              NativeWebsiteFocusApi.DiagnosticWindowClass(remoteClass) == "Mozilla_firefox_[profile]_RemoteWindow" &&
              NativeWebsiteFocusApi.DiagnosticWindowClass(@"C:\Other\path") == "[path-bearing class]",
              "Recognize the remoting class without recording private profile paths");
    }

    private static void CheckWebsiteFocusTrace()
    {
        var lines = new List<string>();
        var state = "foreground=0x101 exe=firefox.exe focus=0x101";
        using var trace = new WebsiteFocusTrace(Dispatcher.CurrentDispatcher, () => state, lines.Add,
            TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(160));
        trace.Mark("before Shell");
        trace.Start();
        Check(trace.IsRunning && lines.Any(x => x.Contains("watch +0ms") && x.Contains("firefox.exe")),
              "Website focus trace starts with an immediate native-style snapshot");
        state = "foreground=0x202 exe=explorer.exe focus=0x0";
        PumpUntil(() => !trace.IsRunning);
        Check(lines.Any(x => x.Contains("watch +") && x.Contains("explorer.exe")) &&
              lines.Any(x => x.Contains("end (completed)")),
              "Website focus trace records subsequent focus changes and stops after the observation period");
        var observations = 0;
        trace.Start(_ => { observations++; return false; });
        Check(observations == 1, "The recovery observer runs immediately and can opt out");
        PumpUntil(() => !trace.IsRunning);
        Check(observations == 1, "Diagnostic observation continues without retrying completed recovery");
        trace.Start(_ => { observations++; return true; });
        trace.Stop("launcher reopened");
        Check(!trace.IsRunning && lines[^1].Contains("end (launcher reopened)"),
              "Reopening the launcher stops the previous observation immediately");
        var snapshot = NativeWebsiteFocusApi.DescribeForeground();
        Check(snapshot.StartsWith("foreground", StringComparison.Ordinal),
              "Native foreground observation reads GUI state without changing the active window");
    }

    private static void CheckWebsiteFocusHandoff(string root)
    {
        var store = new ShortcutStore(Path.Combine(root, "website-handoff.db"));
        var model = new MainViewModel(store, new SettingsStore(Path.Combine(root, "website-handoff-settings.json")));
        var launches = new List<(LaunchPlan Plan, bool Visible)>();
        var accept = false;
        var fail = false;
        var reopen = false;
        var focus = new TestWebsiteFocusApi();
        var browser = new WebsiteWindow(new IntPtr(300), 55, false);
        focus.Windows.Add(browser);
        MainWindow? target = null;
        using var window = new MainWindow(model, launch: plan =>
        {
            launches.Add((plan, target!.IsVisible));
            if (fail) throw new InvalidOperationException("Simulated website launch failure");
            if (reopen) { target.Hide(); target.Show(); }
            return accept;
        }, websiteFocus: new WebsiteForegroundHandoff(focus));
        target = window;
        window.ShowActivated = false;
        window.Left = -10000;
        window.Top = -10000;
        window.Show();
        var source = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        focus.Foreground = source;
        model.SelectedTab = 2;
        var first = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "First site", "", "https://example.com/", null);
        var selected = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Second site", "", "https://example.org/", null);
        model.SaveShortcut(first);
        model.SaveShortcut(selected);
        model.Filter = "site";
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == selected.Id);
        PumpBindings();
        var filter = (TextBox)window.FindName("FilterBox");
        window.TryFocusFilter(Key.F3, ModifierKeys.None);

        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              launches.Count == 1 && launches[0].Plan.FileName == selected.Target &&
              launches[0].Visible && window.IsVisible &&
              model.Filter == "site" && model.SelectedEntry?.Id == selected.Id &&
              focus.Grants.Count == 1 && focus.Activations.Count == 0 &&
              store.Load().Shortcuts.All(x => x.LastLaunchUtcTicks is null),
              "A rejected website launch retains the initiating window, filter and selection without activation or history");
        PumpBindings();
        Check(ReferenceEquals(FocusManager.GetFocusedElement(window), filter),
              "A rejected website launch restores filter focus");

        fail = true;
        var plan = new LaunchPlanner(new WindowsLauncher(() => model.Settings)).Create(selected, false);
        var threw = false;
        try { window.LaunchWebsite(selected, plan); }
        catch (InvalidOperationException ex) when (ex.Message == "Simulated website launch failure") { threw = true; }
        Check(threw && launches.Count == 2 && launches[^1].Visible && window.IsVisible &&
              model.Filter == "site" && model.SelectedEntry?.Id == selected.Id &&
              focus.Activations.Count == 0 && store.Load().Shortcuts.All(x => x.LastLaunchUtcTicks is null),
              "A thrown website launch retains the current session and propagates the original error");
        fail = false;
        accept = true;
        focus.OnActivate = () => Check(window.IsVisible &&
            store.Load().Shortcuts.Single(x => x.Id == selected.Id).LastLaunchUtcTicks is null,
            "Browser foreground is requested before hiding the launcher or recording history");
        window.ActivateClickedShortcut(selected, MouseButton.Left, ModifierKeys.None);
        Check(launches.Count == 3 && launches[^1].Visible && !window.IsVisible &&
              launches[^1].Plan.FileName == selected.Target && focus.Activations.SequenceEqual(new[] { browser }) &&
              store.Load().Shortcuts.Single(x => x.Id == selected.Id).LastLaunchUtcTicks is not null,
              "Accepted mouse website launch activates the associated browser then hides and records history once");
        focus.OnActivate = null;

        window.Show();
        PumpBindings();
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == first.Id);
        focus.Foreground = source;
        reopen = true;
        window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter);
        Check(launches.Count == 4 && launches[^1].Visible && window.IsVisible && focus.Activations.Count == 1,
              "An explicit reopen during a website handoff is not undone by a late hide or activation");
        reopen = false;
        window.Hide();
        window.Show();
        PumpBindings();

        focus.Foreground = source;
        focus.ThrowOnActivate = true;
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == first.Id);
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              launches.Count == 5 && !window.IsVisible &&
              store.Load().Shortcuts.Single(x => x.Id == first.Id).LastLaunchUtcTicks is not null,
              "A focus API failure cannot undo or repeat an accepted URL launch");
        focus.ThrowOnActivate = false;
        window.Show();
        PumpBindings();
        focus.Foreground = source;
        focus.ThrowOnResolve = true;
        model.SelectedRow = model.VisibleRows.Single(row => row.Id == first.Id);
        Check(window.TryHandleLaunchShortcut(Key.Enter, ModifierKeys.None, false, filter) &&
              launches.Count == 6 && !window.IsVisible,
              "Association discovery failure still hands the URL to Windows Shell exactly once");
        focus.ThrowOnResolve = false;
        window.Show();
        PumpBindings();

        model.SelectedTab = 3;
        var exe = Path.Combine(root, "website-handoff-app.exe");
        File.WriteAllText(exe, "Test fixture; never executed.");
        var application = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Application", "", exe, null);
        model.SaveShortcut(application);
        window.ActivateClickedShortcut(application, MouseButton.Left, ModifierKeys.None);
        Check(launches.Count == 7 && launches[^1].Visible && !window.IsVisible &&
              launches[^1].Plan.FileName == exe && focus.Activations.Count == 1,
              "Non-website shortcuts retain launch-before-hide behavior and do not request browser focus");
    }

    private static void CheckHotkeyPunctuation(string root)
    {
        Check(KeyInterop.VirtualKeyFromKey(Key.Oem3) == 0xC0 &&
              KeyInterop.VirtualKeyFromKey(Key.Oem7) == 0xDE,
              "Grave/tilde and apostrophe/quote map to VK_OEM_3 and VK_OEM_7");

        var store = new SettingsStore(Path.Combine(root, "punctuation-hotkey.json"));
        var settings = new LauncherSettings { Hotkey = new HotkeySettings { Key = nameof(Key.OemTilde), Shift = true } };
        store.Save(settings);
        var editor = new SettingsEditor(store.Load(), store.Save) { ShowActivated = false, Left = -10000, Top = -10000 };
        var choice = LogicalDescendants(editor).OfType<ComboBox>().Single(x => x.Name == "HotkeyChoice");
        var options = choice.Items.Cast<SettingsEditor.HotkeyOption>().ToArray();
        Check(options.Count(x => x.Value == nameof(Key.Oem3)) == 1 &&
              options.Single(x => x.Value == nameof(Key.Oem3)).Label.Contains("~") &&
              options.Single(x => x.Value == nameof(Key.Oem7)).Label.Contains("'") &&
              Equals(choice.SelectedValue, nameof(Key.Oem3)),
              "Settings shows both punctuation keys and recognizes the saved tilde alias");
        choice.SelectedValue = nameof(Key.Oem7);
        var save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && store.Load().Hotkey.Key == nameof(Key.Oem7) &&
              store.Load().Hotkey.Shift, "Selecting a punctuation key saves the WPF key name and preserves modifiers");

        var reopened = new SettingsEditor(store.Load(), _ => { });
        try
        {
            var selected = LogicalDescendants(reopened).OfType<ComboBox>().Single(x => x.Name == "HotkeyChoice");
            Check(Equals(selected.SelectedValue, nameof(Key.Oem7)), "Saved punctuation key is selected after reopening");
        }
        finally { reopened.Close(); }

        // Register with a temporary HWND on the CI desktop. No keyboard
        // events are injected and Dispose releases the temporary hotkey.
        using var source = new System.Windows.Interop.HwndSource(
            new System.Windows.Interop.HwndSourceParameters("BadWolfLauncher punctuation hotkey test")
            { Width = 1, Height = 1, WindowStyle = 0 });
        using var hotkey = new GlobalHotkey(source, () => { });
        hotkey.Register(settings.Hotkey);
        var canonical = settings.Hotkey with { Key = nameof(Key.Oem3) };
        hotkey.Register(canonical);
        Check(hotkey.Active == canonical, "Changing an OEM alias does not re-register the same hotkey");
        var quote = canonical with { Key = nameof(Key.Oem7) };
        hotkey.Register(quote);
        Check(hotkey.Active == quote, "Windows registers the apostrophe key with the configured modifiers");
    }

    private static void CheckBranding(MainWindow window)
    {
        var assembly = typeof(MainWindow).Assembly;
        var informational = (System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
            assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
        var expectedVersion = "v" + (informational?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version!.ToString(3));
        var version = (TextBlock)window.FindName("HeaderVersion");
        var headerIcon = (Image)window.FindName("HeaderIcon");
        Check(version.Text == expectedVersion && MainWindow.VersionLabel == expectedVersion &&
              !version.Text.Contains('+'), "Header displays the assembly version without build metadata");
        Check(headerIcon.Source is System.Windows.Media.Imaging.BitmapSource bitmap &&
              bitmap.PixelWidth >= 64 && bitmap.PixelHeight == bitmap.PixelWidth &&
              window.Icon is System.Windows.Media.Imaging.BitmapSource,
              "Header and window load the packaged wolf icon");

        var uri = new Uri("pack://application:,,,/BadWolfLauncher;component/Assets/BadWolfLauncher.ico");
        using var stream = System.Windows.Application.GetResourceStream(uri)?.Stream
            ?? throw new InvalidOperationException("Missing launcher ICO resource");
        using var reader = new BinaryReader(stream);
        Check(reader.ReadUInt16() == 0 && reader.ReadUInt16() == 1, "The packaged resource is an ICO");
        var count = reader.ReadUInt16();
        var sizes = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var width = (int)reader.ReadByte();
            var height = (int)reader.ReadByte();
            sizes.Add(width == 0 ? 256 : width);
            Check(width == height, "Each ICO frame is square");
            reader.ReadBytes(6);
            var length = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            Check(length > 0 && (long)offset + length <= stream.Length, "ICO frame data is present");
        }
        Check(new[] { 16, 24, 32, 48, 64, 128, 256 }.All(sizes.Contains),
              "ICO contains small tray and high-resolution Explorer sizes");
        using var trayIcon = MainWindow.LoadTrayIcon();
        Check(trayIcon.Handle != IntPtr.Zero && trayIcon.Width > 0, "Tray icon loads as a native Windows icon");
    }

    private static void CheckShortcutLabels(MainWindow window)
    {
        static void CheckLabel(FrameworkElement element, string label, string key, object? content)
        {
            Check(Equals(content, label) && element.ToolTip is string hint && hint.Contains(key, StringComparison.Ordinal),
                  $"{label} has a clean label and advertises {key} only in its tooltip");
        }

        var tabs = (TabControl)window.FindName("Tabs");
        var tabLabels = new[] { "Folders", "Files", "Websites", "Applications", "Processes", "Daily notes" };
        for (var i = 0; i < tabLabels.Length; i++)
        {
            var tab = (TabItem)tabs.Items[i];
            CheckLabel(tab, tabLabels[i], $"Ctrl+{i + 1}", tab.Header);
        }
        var radios = new (string Name, string Label, string Key)[]
        {
            ("FolderExplorerRadio", "Explorer", "Alt+1"),
            ("FolderCommanderRadio", "Total Commander", "Alt+2"),
            ("FolderCmdRadio", "CMD", "Alt+3"),
            ("FolderPowerShellRadio", "PowerShell", "Alt+4"),
            ("FolderGitExtensionsRadio", "Git Extensions", "Alt+5"),
            ("FileDefaultRadio", "Default", "Alt+1"),
            ("FileNotepadRadio", "Notepad++", "Alt+2"),
            ("FileFirefoxRadio", "Firefox", "Alt+3"),
            ("FileVisualStudioRadio", "Visual Studio", "Alt+4")
        };
        foreach (var (name, label, key) in radios)
        {
            var radio = (RadioButton)window.FindName(name);
            CheckLabel(radio, label, key, radio.Content);
        }
        var processControls = LogicalDescendants((DependencyObject)window.FindName("ProcessPanel")).ToHashSet();
        var noteControls = LogicalDescendants((DependencyObject)window.FindName("DailyNotes")).ToHashSet();
        var controls = LogicalDescendants(window).OfType<FrameworkElement>().Where(x => !processControls.Contains(x) && !noteControls.Contains(x)).ToArray();
        foreach (var (label, key) in new[]
        {
            ("Settings", "F10"), ("Hide", "Esc"), ("+ Shortcut", "Ctrl+N"),
            ("Edit", "F2"), ("Delete", "Del"), ("Copy", "Ctrl+C"),
            ("← Earlier", "Ctrl+Left"), ("Later →", "Ctrl+Right")
        })
        {
            var button = controls.OfType<Button>().Single(x => Equals(x.Content, label));
            CheckLabel(button, label, key, button.Content);
        }
        var groupButton = controls.OfType<Button>().Single(x =>
            x.ToolTip is string tip && tip.Contains("Ctrl+Shift+N", StringComparison.Ordinal));
        Check(groupButton.Content is string groupLabel && groupLabel is "+ Group" or "+ Subgroup",
              "Group button displays only its action name");
        var filter = controls.OfType<TextBlock>().Single(x => x.Text == "Filter");
        CheckLabel(filter, "Filter", "F3", filter.Text);
        var filterBox = (TextBox)window.FindName("FilterBox");
        Check(filterBox.ToolTip is string filterHint && filterHint.Contains("F3"),
              "Filter input exposes its keyboard shortcut");
        var footer = (TextBlock)window.FindName("FooterKeyboardHint");
        Check(footer.Text == $"Zoom: {window.ZoomPercent}%" && footer.ToolTip is string shortcuts &&
              shortcuts.Contains("Ctrl+mouse wheel") && shortcuts.Contains("F10"),
              "Footer shows the scale without a visible keyboard shortcut legend");
    }

    private static void CheckLibraryShortcuts(MainWindow window, MainViewModel model, string root)
    {
        var bindings = new (Key Key, ModifierKeys Modifiers, MainWindow.LibraryAction Action)[]
        {
            (Key.F10, ModifierKeys.None, MainWindow.LibraryAction.Settings),
            (Key.N, ModifierKeys.Control, MainWindow.LibraryAction.AddShortcut),
            (Key.N, ModifierKeys.Control | ModifierKeys.Shift, MainWindow.LibraryAction.AddGroup),
            (Key.Delete, ModifierKeys.None, MainWindow.LibraryAction.Delete),
            (Key.C, ModifierKeys.Control, MainWindow.LibraryAction.Copy),
            (Key.Left, ModifierKeys.Control, MainWindow.LibraryAction.Earlier),
            (Key.Right, ModifierKeys.Control, MainWindow.LibraryAction.Later)
        };
        foreach (var binding in bindings)
            Check(MainWindow.ResolveLibraryShortcut(binding.Key, binding.Modifiers, false) == binding.Action,
                  $"Keyboard action {binding.Action} resolves to the same action as its button");
        Check(bindings.Take(3).All(x => MainWindow.ResolveLibraryShortcut(x.Key, x.Modifiers, true) == x.Action),
              "Settings and add actions remain available while editing the filter");
        Check(bindings.Skip(3).All(x => MainWindow.ResolveLibraryShortcut(x.Key, x.Modifiers, true) is null),
              "Text editing keeps native copy, delete and word navigation");
        Check(MainWindow.ResolveLibraryShortcut(Key.N, ModifierKeys.None, false) is null &&
              MainWindow.ResolveLibraryShortcut(Key.C, ModifierKeys.Control | ModifierKeys.Shift, false) is null &&
              MainWindow.ResolveLibraryShortcut(Key.Delete, ModifierKeys.Control, false) is null &&
              MainWindow.ResolveLibraryShortcut(Key.Left, ModifierKeys.None, false) is null &&
              MainWindow.ResolveLibraryShortcut(Key.F10, ModifierKeys.Shift, false) is null,
              "Unrelated or modified keystrokes are not consumed");

        model.SelectedTab = 3;
        model.Filter = "";
        var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Keyboard ordering");
        model.SaveGroup(group);
        var exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var first = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Keyboard first", "", exe, group.Id);
        var second = first with { Id = Guid.NewGuid(), Name = "Keyboard second" };
        model.SaveShortcut(first);
        model.SaveShortcut(second);
        PumpBindings();
        Guid[] Order() => model.VisibleRows.Where(x => x.Item.ParentId == group.Id).Select(x => x.Id).ToArray();
        Check(model.SelectedEntry?.Id == second.Id && Order().SequenceEqual(new[] { first.Id, second.Id }),
              "Keyboard reorder test starts with the second sibling selected");
        Check(window.TryHandleLibraryShortcut(Key.Left, ModifierKeys.Control, false, false) &&
              Order().SequenceEqual(new[] { second.Id, first.Id }) && model.SelectedEntry?.Id == second.Id,
              "Ctrl+Left moves the selected shortcut earlier and retains selection");
        Check(window.TryHandleLibraryShortcut(Key.Right, ModifierKeys.Control, true, false) &&
              Order().SequenceEqual(new[] { second.Id, first.Id }), "Held shortcut keys do not repeat actions");
        Check(!window.TryHandleLibraryShortcut(Key.Right, ModifierKeys.Control, false, true) &&
              Order().SequenceEqual(new[] { second.Id, first.Id }), "Ctrl+Right in the filter does not reorder");
        Check(window.TryHandleLibraryShortcut(Key.Right, ModifierKeys.Control, false, false) &&
              Order().SequenceEqual(new[] { first.Id, second.Id }), "Ctrl+Right moves the selected shortcut later");
        Check(new ShortcutStore(Path.Combine(root, "library.db")).Load().Shortcuts
                  .Where(x => x.GroupId == group.Id).OrderBy(x => x.SortOrder).Select(x => x.Id)
                  .SequenceEqual(new[] { first.Id, second.Id }), "Keyboard reorder persists the sibling order");

        model.Filter = "Keyboard";
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == second.Id);
        Check(!window.CanExecuteLibraryAction(MainWindow.LibraryAction.Earlier) &&
              window.TryHandleLibraryShortcut(Key.Left, ModifierKeys.Control, false, false) &&
              Order().SequenceEqual(new[] { first.Id, second.Id }), "Filtering prevents keyboard reordering");
        model.Filter = "";
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == group.Id);
        Check(!window.CanExecuteLibraryAction(MainWindow.LibraryAction.Copy) &&
              window.CanExecuteLibraryAction(MainWindow.LibraryAction.Delete),
              "Copy requires a shortcut but Delete also supports groups");
        model.SelectedRow = null;
        Check(bindings.Take(3).All(x => window.CanExecuteLibraryAction(x.Action)) &&
              bindings.Skip(3).All(x => !window.CanExecuteLibraryAction(x.Action)),
              "Selection-dependent keyboard actions match button enablement");
        Check(window.TryHandleLibraryShortcut(Key.Delete, ModifierKeys.None, false, false) &&
              window.TryHandleLibraryShortcut(Key.C, ModifierKeys.Control, false, false),
              "Delete and Copy without selection are safe no-ops");
        // Modal actions use the same dispatch as buttons, but never open
        // a real confirmation or editor during automated input tests.
        Check(window.TryHandleLibraryShortcut(Key.N, ModifierKeys.Control, true, false) &&
              window.TryHandleLibraryShortcut(Key.N, ModifierKeys.Control | ModifierKeys.Shift, true, false) &&
              window.TryHandleLibraryShortcut(Key.F10, ModifierKeys.None, true, false),
              "Repeat suppression applies to settings and both add dialogs");
    }

    private static void CheckZoom(MainWindow window, MainViewModel model, string root)
    {
        model.SelectedTab = 2;
        Check(!window.TrySelectMode(Key.D1, ModifierKeys.Alt), "Websites have no opening-mode hotkeys");
        model.SelectedTab = 3;
        Check(!window.TrySelectMode(Key.D1, ModifierKeys.Alt), "Applications have no opening-mode hotkeys");
        var layout = (FrameworkElement)window.Content;
        Check(window.ZoomPercent == 100 && layout.LayoutTransform.Value.M11 == 1, "Main window starts at normal scale");
        Check(!window.TryZoomWheel(120, ModifierKeys.None) &&
              !window.TryZoomWheel(120, ModifierKeys.Control | ModifierKeys.Shift) &&
              window.ZoomPercent == 100, "Normal scrolling and other modifier chords do not zoom");
        Check(window.TryZoomWheel(60, ModifierKeys.Control) && window.ZoomPercent == 100 &&
              window.TryZoomWheel(60, ModifierKeys.Control) && window.ZoomPercent == 110,
              "High-resolution wheel deltas accumulate to one zoom step");
        Check(Math.Abs(layout.LayoutTransform.Value.M11 - 1.1) < 0.0001 &&
              new SettingsStore(Path.Combine(root, "settings.json")).Load().ZoomPercent == 110,
              "Wheel zoom updates layout and persists the setting immediately");
        Check(window.TryZoomWheel(240, ModifierKeys.Control) && window.ZoomPercent == 130,
              "Multiple wheel detents apply multiple steps");
        Check(window.TryZoomWheel(-120, ModifierKeys.Control) && window.ZoomPercent == 120,
              "Wheel down reduces the scale");
        Check(window.TryZoomWheel(12000, ModifierKeys.Control) && window.ZoomPercent == LauncherZoom.Maximum,
              "Zoom stops at the upper bound");
        Check(window.TryZoomWheel(-12000, ModifierKeys.Control) && window.ZoomPercent == LauncherZoom.Minimum,
              "Zoom stops at the lower bound");
        model.SelectedTab = 5;
        window.UpdateLayout();
        PumpBindings();
        var notePanel = (DailyNotesPanel)window.FindName("DailyNotes");
        var noteText = LogicalDescendants(notePanel).OfType<TextBox>().First(x => x.AcceptsReturn);
        var noteTransform = noteText.TransformToAncestor(window);
        var origin = noteTransform.Transform(new Point(0, 0));
        var unit = noteTransform.Transform(new Point(1, 0));
        Check(Math.Abs(unit.X - origin.X - 1) < 0.0001 &&
              Math.Abs(noteText.FontSize - notePanel.FontSize * 0.6) < 0.0001,
              "Daily note zoom preserves the native caret's unscaled pixel geometry while resizing the font");
        Check(noteText.CaretBrush is SolidColorBrush caretBrush && caretBrush.Color.A > 0,
              "The native note caret remains enabled even in an empty editor");
        var originalNote = noteText.Text;
        noteText.Text = "asd\r\n";
        noteText.CaretIndex = noteText.Text.Length;
        window.UpdateLayout();
        var firstLine = noteText.GetRectFromCharacterIndex(0);
        var blankLine = noteText.GetRectFromCharacterIndex(noteText.CaretIndex);
        Check(!firstLine.IsEmpty && !blankLine.IsEmpty && blankLine.Height > 0 && blankLine.Y > firstLine.Y,
              "Native caret geometry reaches the next, empty line at minimum zoom");
        noteText.Text = originalNote;
        window.ResetZoom();
        model.SelectedTab = 3;
        Check(window.ZoomPercent == LauncherZoom.Default && model.Settings.ZoomPercent == 100 &&
              layout.LayoutTransform.Value.M11 == 1,
              "Reset restores and saves the original interface scale");
    }

    private static void CheckBackgroundTransparency(string root)
    {
        var store = new SettingsStore(Path.Combine(root, "transparency-settings.json"));
        store.Save(new LauncherSettings { BackgroundTransparencyPercent = 30 });
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "transparency-library.db")), store);
        using var window = new MainWindow(model, launch: _ => true)
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        window.Show();
        window.UpdateLayout();
        PumpBindings();
        var backdrop = (Border)window.FindName("MainBackdrop");
        var layout = (Grid)window.FindName("RootLayout");
        var header = (Border)window.FindName("HeaderBand");
        Check(window.AllowsTransparency && window.WindowStyle == WindowStyle.None &&
              ColorOf(window.Background).A == 0 && Math.Abs(backdrop.Opacity - 0.7) < 0.0001,
              "The native layered main window uses the saved backdrop transparency");
        Check(window.Opacity == 1 && layout.Opacity == 1 && header.Opacity == 1 &&
              ColorOf(header.Background).A == 255 && !backdrop.IsHitTestVisible,
              "Only the backdrop fades; content and the header remain opaque");

        var editor = window.CreateSettingsEditor(model.SaveSettings);
        var slider = LogicalDescendants(editor).OfType<Slider>().Single(x => x.Name == "BackgroundTransparencySlider");
        var value = LogicalDescendants(editor).OfType<TextBlock>().Single(x => x.Name == "BackgroundTransparencyValue");
        var clickThrough = LogicalDescendants(editor).OfType<CheckBox>().Single(x => x.Name == "BackgroundClickThroughCheckBox");
        Check(!clickThrough.IsEnabled && clickThrough.IsChecked == false,
              "Click-through starts disabled and unchecked below 100 percent");
        Check(slider.Minimum == 0 && slider.Maximum == 100 && slider.Value == 30 &&
              slider.IsSnapToTickEnabled && slider.TickFrequency == 1 && value.Text == "30%",
              "Settings shows the stored transparency with a percentage slider");
        slider.Value = 75;
        Check(Math.Abs(backdrop.Opacity - 0.25) < 0.0001 && value.Text == "75%" &&
              store.Load().BackgroundTransparencyPercent == 30 && model.Settings.BackgroundTransparencyPercent == 30,
              "Dragging the slider previews the background without saving");
        Check(!editor.AllowsTransparency && editor.Opacity == 1,
              "Settings remains opaque while previewing the main background");
        slider.Value = 100;
        Check(Math.Abs(backdrop.Opacity - 1.0 / 255.0) < 0.0001 && window.Opacity == 1,
              "Maximum transparency retains a nonzero hit-test alpha and opaque controls");
        Check(clickThrough.IsEnabled && clickThrough.IsChecked == false,
              "Click-through becomes available at 100 percent without enabling itself");
        clickThrough.IsChecked = true;
        Check(backdrop.Opacity == 0 && window.Opacity == 1 && header.Opacity == 1 &&
              !store.Load().AllowBackgroundClickThrough,
              "Opt-in previews zero-alpha background without fading the controls or persisting");
        CheckBackgroundAlpha(layout, 0);
        clickThrough.IsChecked = false;
        Check(Math.Abs(backdrop.Opacity - 1.0 / 255.0) < 0.0001,
              "Unchecking click-through immediately restores the input-blocking backdrop");
        CheckBackgroundAlpha(layout, 1);
        clickThrough.IsChecked = true;
        slider.Value = 99;
        Check(!clickThrough.IsEnabled && clickThrough.IsChecked == false && backdrop.Opacity > 0,
              "Reducing transparency automatically clears and disables click-through");
        slider.Value = 100;
        Check(clickThrough.IsEnabled && clickThrough.IsChecked == false &&
              Math.Abs(backdrop.Opacity - 1.0 / 255.0) < 0.0001,
              "Returning to 100 percent does not silently re-enable click-through");
        slider.Value = 0;
        Check(backdrop.Opacity == 1 && value.Text == "0%", "Zero transparency restores the opaque background");
        slider.Value = 100;
        clickThrough.IsChecked = true;
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(editor.Close));
        Check(editor.ShowDialog() != true && Math.Abs(backdrop.Opacity - 0.7) < 0.0001 &&
              store.Load().BackgroundTransparencyPercent == 30 && !store.Load().AllowBackgroundClickThrough,
              "Closing an unsaved dialog rolls back both transparency and click-through");

        editor = window.CreateSettingsEditor(model.SaveSettings);
        slider = LogicalDescendants(editor).OfType<Slider>().Single(x => x.Name == "BackgroundTransparencySlider");
        slider.Value = 55;
        var save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && store.Load().BackgroundTransparencyPercent == 55 &&
              Math.Abs(backdrop.Opacity - 0.45) < 0.0001,
              "Save persists the previewed percentage without reverting it");

        var originalColor = ColorOf(backdrop.Background);
        ThemeManager.Apply(LauncherTheme.Light);
        PumpBindings();
        Check(ColorOf(backdrop.Background) != originalColor && Math.Abs(backdrop.Opacity - 0.45) < 0.0001 &&
              ColorOf(header.Background).A == 255,
              "Changing theme updates the backdrop color without resetting transparency");
        ThemeManager.Apply(LauncherTheme.Dark);
        PumpBindings();
        Check(ColorOf(backdrop.Background) == originalColor && Math.Abs(backdrop.Opacity - 0.45) < 0.0001,
              "Dark theme restores its own backdrop color at the same transparency");
        window.Hide();
        window.Show();
        Check(Math.Abs(backdrop.Opacity - 0.45) < 0.0001, "Hide and show preserve background transparency");
        using var restarted = new MainWindow(new MainViewModel(
            new ShortcutStore(Path.Combine(root, "transparency-restart.db")), store), launch: _ => true);
        Check(Math.Abs(((Border)restarted.FindName("MainBackdrop")).Opacity - 0.45) < 0.0001,
              "A new main window restores the saved transparency");

        editor = window.CreateSettingsEditor(model.SaveSettings);
        slider = LogicalDescendants(editor).OfType<Slider>().Single(x => x.Name == "BackgroundTransparencySlider");
        clickThrough = LogicalDescendants(editor).OfType<CheckBox>().Single(x => x.Name == "BackgroundClickThroughCheckBox");
        slider.Value = 100;
        clickThrough.IsChecked = true;
        save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && store.Load().BackgroundTransparencyPercent == 100 &&
              store.Load().AllowBackgroundClickThrough && backdrop.Opacity == 0,
              "Saving 100 percent transparency with click-through persists both preferences");

        using var clickThroughRestart = new MainWindow(new MainViewModel(
            new ShortcutStore(Path.Combine(root, "clickthrough-restart.db")), store), launch: _ => true);
        Check(((Border)clickThroughRestart.FindName("MainBackdrop")).Opacity == 0,
              "Click-through is restored on restart");
        editor = window.CreateSettingsEditor(model.SaveSettings);
        slider = LogicalDescendants(editor).OfType<Slider>().Single(x => x.Name == "BackgroundTransparencySlider");
        clickThrough = LogicalDescendants(editor).OfType<CheckBox>().Single(x => x.Name == "BackgroundClickThroughCheckBox");
        Check(slider.Value == 100 && clickThrough.IsEnabled && clickThrough.IsChecked == true,
              "Reopened Settings shows the saved click-through state");
        slider.Value = 80;
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(editor.Close));
        Check(editor.ShowDialog() != true && backdrop.Opacity == 0 && store.Load().AllowBackgroundClickThrough,
              "Cancel restores previously saved click-through");
        window.ApplyBackgroundTransparency(80, true);
        Check(Math.Abs(backdrop.Opacity - 0.2) < 0.0001,
              "A true click-through setting cannot bypass the 100 percent threshold");
        window.ApplyBackgroundTransparency(100, true);

        editor = window.CreateSettingsEditor(model.SaveSettings);
        slider = LogicalDescendants(editor).OfType<Slider>().Single(x => x.Name == "BackgroundTransparencySlider");
        slider.Value = 80;
        save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && store.Load().BackgroundTransparencyPercent == 80 &&
              !store.Load().AllowBackgroundClickThrough && Math.Abs(backdrop.Opacity - 0.2) < 0.0001,
              "Saving less than 100 percent clears the stored click-through choice");

        Check(!window.TryHideOnBackgroundClick() && window.IsVisible,
              "Background click does not hide below 100 percent transparency");
        window.ApplyBackgroundTransparency(100, false);
        Check(!window.TryHideOnBackgroundClick() && window.IsVisible,
              "Background click does not hide when click-through is disabled");
        window.ApplyBackgroundTransparency(100, true);
        var owned = new Window { Owner = window, ShowActivated = false, Left = -10000, Top = -10000 };
        owned.Show();
        try { Check(!window.TryHideOnBackgroundClick() && window.IsVisible && owned.IsVisible,
                    "Background click does not hide an open owned editor"); }
        finally { owned.Close(); }
        Check(!window.TryHideOnAltTab() && window.IsVisible,
              "Click-through does not change the independent Alt+Tab setting");
        Check(window.TryHideOnBackgroundClick() && !window.IsVisible,
              "Background click hides the launcher without closing it");
        Check(!window.TryHideOnBackgroundClick(), "Background click does nothing while hidden");
        window.Show();
        window.ApplyBackgroundTransparency(80, false);
        Check(new[] { 0x0201, 0x0204, 0x0207, 0x020B }.All(WindowsKeyHook.IsMouseButtonDown) &&
              new[] { 0x0200, 0x0202, 0x0205, 0x0208, 0x020A, 0x020C, 0x020E }.All(x => !WindowsKeyHook.IsMouseButtonDown(x)),
              "Mouse observer only handles button-down edges, not movement, wheel or release");

        if (Environment.GetEnvironmentVariable("BADWOLF_TEST_NATIVE_WIN_KEY") == "1")
            CheckNativeBackgroundHitTest(window);
    }

    private static void CheckBackgroundAlpha(Grid layout, byte expected)
    {
        layout.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(layout.ActualWidth),
            (int)Math.Ceiling(layout.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(layout);
        byte AlphaAt(int x, int y)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return pixel[3];
        }
        Check(AlphaAt(2, bitmap.PixelHeight / 2) == expected &&
              AlphaAt(5, 10) == 255, "Rendered empty backdrop alpha is " + expected + " while the header is opaque");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeHitPoint
    {
        public int X, Y;
    }

    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern IntPtr NativeWindowFromPoint(NativeHitPoint point);
    [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeGetCursorPos(out NativeHitPoint point);
    [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool NativeSetCursorPos(int x, int y);

    private static void CheckNativeBackgroundHitTest(MainWindow window)
    {
        // Opt-in native delivery test on an isolated CI desktop. Query hit
        // testing on two controlled windows; inject only after confirming
        // the intended test HWND is the actual mouse target.
        var behind = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Background = Brushes.White, Width = 900, Height = 600,
            Left = 20, Top = 20
        };
        window.Hide();
        window.Left = 20;
        window.Top = 20;
        window.Width = 800;
        window.Height = 500;
        window.Topmost = true;
        behind.Show();
        try
        {
            window.ApplyBackgroundTransparency(100, false);
            window.Show();
            window.UpdateLayout();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var behindHwnd = new System.Windows.Interop.WindowInteropHelper(behind).Handle;
            IntPtr At(double x, double y)
            {
                var point = window.PointToScreen(new Point(x, y));
                return NativeWindowFromPoint(new NativeHitPoint { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) });
            }
            bool WaitForHit(Func<bool> condition)
            {
                if (condition()) return true;
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
                timer.Tick += (_, _) =>
                {
                    if (condition() || deadline.ElapsedMilliseconds >= 1500) frame.Continue = false;
                };
                timer.Start();
                try { Dispatcher.PushFrame(frame); }
                finally { timer.Stop(); }
                return condition();
            }
            var emptyY = window.ActualHeight / 2;
            PumpBindings();
            if (!WaitForHit(() => At(2, emptyY) == hwnd && At(5, 10) == hwnd))
            {
                Console.WriteLine("SKIP: Native click-through hit test (controlled windows are not topmost on the interactive desktop)");
                return;
            }
            Check(At(2, emptyY) == hwnd, "Native hit testing blocks clicks with click-through disabled at 100 percent");
            window.ApplyBackgroundTransparency(100, true);
            Check(WaitForHit(() => At(2, emptyY) == behindHwnd) && At(5, 10) == hwnd,
                  "Native hit testing passes empty pixels through while retaining opaque controls");
            window.ApplyBackgroundTransparency(99, true);
            Check(WaitForHit(() => At(2, emptyY) == hwnd), "Native hit testing blocks clicks below maximum transparency");

            window.Activate();
            if (!WaitForHit(() => NativeForegroundWindow() == hwnd))
            {
                Console.WriteLine("SKIP: Native background dismissal (no interactive foreground test window)");
                return;
            }
            window.EnsureWindowsKeyHook();
            Check(NativeGetCursorPos(out var originalCursor), "Read cursor position for native mouse test");
            var clicks = 0;
            behind.PreviewMouseDown += (_, _) => clicks++;
            try
            {
                void Click(double x, double y, IntPtr expectedTarget)
                {
                    var p = window.PointToScreen(new Point(x, y));
                    var sx = (int)Math.Round(p.X);
                    var sy = (int)Math.Round(p.Y);
                    Check(NativeSetCursorPos(sx, sy), "Move cursor to controlled test window");
                    Check(NativeForegroundWindow() == hwnd &&
                          NativeWindowFromPoint(new NativeHitPoint { X = sx, Y = sy }) == expectedTarget,
                          "Native mouse test confirms the controlled foreground and click target");
                    var task = Task.Run(() => NativeSendInput(2, new[]
                    {
                        new NativeInput { Type = 0, Data = new NativeInputUnion { Mouse = new NativeMouseInput { Flags = 2 } } },
                        new NativeInput { Type = 0, Data = new NativeInputUnion { Mouse = new NativeMouseInput { Flags = 4 } } }
                    }, Marshal.SizeOf<NativeInput>()));
                    PumpUntil(() => task.IsCompleted);
                    Check(task.GetAwaiter().GetResult() == 2, "Native mouse test submits both click edges");
                }

                window.ApplyBackgroundTransparency(100, false);
                Check(WaitForHit(() => At(2, emptyY) == hwnd), "Disabled click-through retains the launcher target");
                Click(2, emptyY, hwnd);
                PumpBindings();
                Check(window.IsVisible && clicks == 0, "Clicking blocked background does not hide or reach the other window");

                window.ApplyBackgroundTransparency(100, true);
                Check(WaitForHit(() => At(2, emptyY) == behindHwnd), "Enabled click-through exposes the underlying test window");
                Click(5, 10, hwnd);
                PumpBindings();
                Check(window.IsVisible && clicks == 0, "Clicking the opaque header does not hide the launcher");

                Click(2, emptyY, behindHwnd);
                PumpUntil(() => !window.IsVisible && clicks == 1);
                Check(!window.IsVisible && clicks == 1,
                      "Native click-through delivers the original click exactly once and hides the launcher");
                window.Show();
                window.Activate();
                Check(WaitForHit(() => NativeForegroundWindow() == hwnd), "Launcher can reopen after background dismissal");
                behind.Activate();
                Check(WaitForHit(() => NativeForegroundWindow() == behindHwnd) && window.IsVisible,
                      "A focus change without a mouse click does not dismiss the launcher");
            }
            finally { NativeSetCursorPos(originalCursor.X, originalCursor.Y); }
        }
        finally
        {
            window.Hide();
            window.Topmost = false;
            window.ApplyBackgroundTransparency(80, false);
            behind.Close();
        }
    }

    private sealed class TestProcessWatchService : IProcessWatchService
    {
        internal readonly List<RunningProcess> Live = new();
        internal readonly List<(RunningProcess[] Targets, bool Force)> Closes = new();
        internal readonly List<WatchedProcess> Starts = new();
        internal bool RequireForce;
        public IReadOnlyList<RunningProcess> Read()
        {
            lock (Live) return Live.ToArray();
        }
        public Task<IReadOnlyList<RunningProcess>> CloseAsync(IReadOnlyList<RunningProcess> targets, bool force)
        {
            lock (Live)
            {
                Closes.Add((targets.ToArray(), force));
                if (!force && RequireForce) return Task.FromResult<IReadOnlyList<RunningProcess>>(targets);
                Live.RemoveAll(x => targets.Any(y => WindowsProcessWatchService.SameIdentity(x, y)));
                return Task.FromResult<IReadOnlyList<RunningProcess>>(Array.Empty<RunningProcess>());
            }
        }
        public void Start(WatchedProcess watch)
        {
            lock (Live)
            {
                Starts.Add(watch);
                Live.Add(new RunningProcess(8500 + Starts.Count, 10 + Starts.Count, watch.ExecutablePath, false));
            }
        }
    }

    private static void CheckDailyNotesPanel(string root)
    {
        var path = Path.Combine(root, "daily-panel.json");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var store = new DailyNotesStore(path);
        store.Save(new Dictionary<DateOnly, List<DailyNote>>
        {
            [today.AddMonths(-2)] = new() { new("historic note", "1h") }
        });
        var allowDelete = false;
        using var panel = new DailyNotesPanel();
        var confirmations = 0;
        panel.Configure(path, _ => { confirmations++; return allowDelete; });
        var cards = (StackPanel)panel.FindName("NoteCards");
        var add = (Button)panel.FindName("AddButton");
        Check(cards.Children.Count == 1 && !add.IsEnabled, "An empty day has a single blank draft");
        panel.AddNote();
        Check(cards.Children.Count == 1, "Adding cannot duplicate the blank draft");
        var inputs = LogicalDescendants(cards).OfType<TextBox>().ToArray();
        inputs.Single(x => x.AcceptsReturn).Text = "Daily work";
        inputs.Single(x => !x.AcceptsReturn).Text = "2h 30m";
        Check(add.IsEnabled && store.Load()[today].Single().Duration == "2h 30m", "Daily edits save immediately");
        panel.AddNote();
        Check(cards.Children.Count == 2 && !add.IsEnabled, "A filled note allows one additional draft");
        Button DraftDelete() => LogicalDescendants((DependencyObject)cards.Children[1]).OfType<Button>()
            .Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Delete note");
        DraftDelete().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(cards.Children.Count == 1 && confirmations == 0 && add.IsEnabled,
            "An untouched empty draft is deleted without confirmation");
        panel.AddNote();
        var draftText = LogicalDescendants((DependencyObject)cards.Children[1]).OfType<TextBox>().Single(x => x.AcceptsReturn);
        draftText.Text = "edited";
        draftText.Text = "";
        DraftDelete().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(cards.Children.Count == 2 && confirmations == 1, "An edited and cleared draft still requires confirmation");
        allowDelete = true;
        DraftDelete().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(cards.Children.Count == 1 && confirmations == 2, "Confirmed deletion removes an edited empty draft");
        allowDelete = false;
        ((Button)panel.FindName("PreviousDay")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(cards.Children.Count == 1 && !add.IsEnabled, "Previous day is independent");
        ((Button)panel.FindName("NextDay")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(LogicalDescendants(cards).OfType<TextBox>().Any(x => x.Text == "Daily work"), "Date navigation restores the note");
        panel.OpenArchive();
        ((TextBox)panel.FindName("ArchiveSearch")).Text = "historic";
        Check(((StackPanel)panel.FindName("ArchiveResults")).Children.OfType<Button>().Count() == 1, "Archive searches note text");
        panel.CloseOverlay();
        var delete = LogicalDescendants(cards).OfType<Button>().Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Delete note");
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(store.Load().ContainsKey(today), "Cancelled note deletion preserves data");
        allowDelete = true;
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!store.Load().ContainsKey(today), "Confirmed deletion removes the last saved note");
        ((Button)panel.FindName("DateButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((CheckBox)panel.FindName("OnlyNotes")).IsChecked = true;
        Check(((System.Windows.Controls.Primitives.UniformGrid)panel.FindName("CalendarDays")).Children.OfType<Button>().Count() == 1,
            "Filtered calendar contains only days with notes");
    }

    private static void CheckProcessWatchPanel(string root)
    {
        var settings = new SettingsStore(Path.Combine(root, "process-panel-settings.json"));
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "process-panel.db")), settings);
        using var window = new MainWindow(model, launch: _ => throw new InvalidOperationException("Unexpected shortcut launch"))
        { ShowActivated = false, Left = -10000, Top = -10000 };
        var first = new WatchedProcess(Path.Combine(root, "tracked.exe"), "Tracked", "--test");
        var other = new WatchedProcess(Path.Combine(root, "other.exe"), "Other");
        var service = new TestProcessWatchService();
        service.Live.Add(new RunningProcess(4001, 11, first.ExecutablePath, false));
        service.Live.Add(new RunningProcess(4002, 12, other.ExecutablePath, true));
        service.Live.Add(new RunningProcess(4003, 13, Path.Combine(root, "elsewhere", "tracked.exe"), false));
        var allowForce = false;
        var errors = new List<string>();
        var confirmations = new List<string>();
        var panel = (ProcessWatchPanel)window.FindName("ProcessPanel");
        panel.Configure(model, message =>
        {
            confirmations.Add(message);
            return !message.Contains("Force close", StringComparison.Ordinal) || allowForce;
        }, errors.Add, service);
        window.Show();
        model.SelectedTab = 4;
        window.UpdateLayout();
        PumpBindings();
        Check(panel.IsVisible && !((FrameworkElement)window.FindName("ShortcutLibrary")).IsVisible &&
              !((FrameworkElement)window.FindName("ActionToolbar")).IsVisible && panel.WatchCount == 0,
              "Processes tab starts empty and hides library-specific controls");

        var picker = new RunningProcessPicker(service.Read());
        var choices = LogicalDescendants(picker).OfType<ListBox>().Single();
        choices.SelectedItem = service.Live[0];
        var add = LogicalDescendants(picker).OfType<Button>().Single(x => Equals(x.Content, "Add"));
        picker.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(picker.ShowDialog() == true && picker.Result?.ExecutablePath == first.ExecutablePath,
              "Process picker returns the selected currently running executable");

        model.SaveSettings(model.Settings with { WatchedProcesses = new[] { first, other } });
        PumpBindings();
        Check(panel.WatchCount == 2 && settings.Load().WatchedProcesses.SequenceEqual(new[] { first, other }),
              "Only explicitly watched processes appear in the list and survive persistence");
        var list = (ListBox)panel.FindName("ProcessList");
        var refresh = panel.RefreshAsync();
        PumpUntil(() => refresh.IsCompleted);
        refresh.GetAwaiter().GetResult();
        PumpUntil(() => ((ProcessWatchRow)list.Items[0]).Status == "Running (1)");
        Check(((ProcessWatchRow)list.Items[1]).Status == "Not responding (1)" &&
              ((ProcessWatchRow)list.Items[0]).Pids == "4001",
              "Statuses distinguish running and nonresponsive processes and match full executable paths");

        panel.FilterInput.Text = "Tracked";
        Check(panel.WatchCount == 1, "Processes has its own independent filter");
        panel.FilterInput.Text = "";
        Check(panel.WatchCount == 2 && model.Filter == "", "Process filtering does not affect the shortcut library");
        list.SelectedIndex = 0;
        Check(!panel.TryHandleKey(Key.Delete, ModifierKeys.None, false, true),
              "Delete edits text instead of closing a process while a text field is focused");
        Check(panel.TryHandleKey(Key.Delete, ModifierKeys.None, true, false) && service.Closes.Count == 0,
              "Repeated Delete is consumed without repeating a close operation");
        Check(panel.TryHandleKey(Key.Delete, ModifierKeys.None, false, false), "Delete invokes the selected process close action");
        PumpUntil(() => !panel.IsWorking && service.Closes.Count == 1);
        Check(service.Closes[0].Targets.Single().Pid == 4001 && !service.Closes[0].Force &&
              panel.WatchCount == 2 && service.Read().Any(x => x.Pid == 4003),
              "Delete closes only the confirmed executable instances and retains the watch entry");
        var restart = panel.ExecuteAsync(true);
        PumpUntil(() => restart.IsCompleted);
        restart.GetAwaiter().GetResult();
        Check(service.Starts.SequenceEqual(new[] { first }),
              "Restart of a stopped entry starts the saved executable with its configured arguments");

        service.RequireForce = true;
        var close = panel.ExecuteAsync(false);
        PumpUntil(() => close.IsCompleted);
        close.GetAwaiter().GetResult();
        Check(service.Closes.Count == 2 && service.Read().Any(x => x.ExecutablePath == first.ExecutablePath) &&
              confirmations.Any(x => x.Contains("Force close", StringComparison.Ordinal)),
              "A failed graceful close cannot force-terminate without separate approval");
        allowForce = true;
        close = panel.ExecuteAsync(false);
        PumpUntil(() => close.IsCompleted);
        close.GetAwaiter().GetResult();
        Check(service.Closes.Count == 4 && service.Closes[^1].Force &&
              !service.Read().Any(x => x.ExecutablePath == first.ExecutablePath) && errors.Count == 0,
              "Force close operates only on the previously confirmed process identities");
        list.SelectedIndex = 1;
        panel.RemoveSelected();
        Check(panel.WatchCount == 1 && service.Closes.Count == 4 && service.Read().Any(x => x.Pid == 4002),
              "Remove forgets a watch entry without closing its running process");
        Check(model.ResolveKeyboardTarget(true) is null && !window.TrySelectMode(Key.D1, ModifierKeys.Alt),
              "Shortcut launching and opening modes are inactive on Processes");
        model.SelectedTab = 0;
        PumpBindings();
        Check(!panel.IsVisible && ((FrameworkElement)window.FindName("ShortcutLibrary")).IsVisible,
              "Switching back restores the shortcut library");

        var actual = new WindowsProcessWatchService();
        Check(!actual.Read().Any(x => x.Pid == Environment.ProcessId), "Native process catalog excludes the launcher itself");
        // Verify native identity checks against a disposable child process,
        // never against a user's or runner's unrelated application.
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            RunningProcess? target = null;
            PumpUntil(() => (target = actual.Read().FirstOrDefault(x => x.Pid == child.Id)) is not null);
            var identity = target!;
            Check(!WindowsProcessWatchService.SameIdentity(identity, identity with { Created = identity.Created + 1 }),
                  "Native process identity includes the creation timestamp");
            var stale = actual.CloseAsync(new[] { identity with { Created = identity.Created + 1 } }, force: true);
            PumpUntil(() => stale.IsCompleted);
            Check(stale.GetAwaiter().GetResult().Count == 0 && !child.HasExited,
                  "A stale identity cannot terminate the controlled child process");
            var terminate = actual.CloseAsync(new[] { identity }, force: true);
            PumpUntil(() => terminate.IsCompleted && child.HasExited);
            Check(terminate.GetAwaiter().GetResult().Count == 0, "Native close targets only the verified disposable child");
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
    }

    private static void CheckShortcutNotes(string root)
    {
        const string privateText = "  Example test secret !@#\r\nUnicode: \u0407 \u00E8\n  ";
        var encrypted = ShortcutNotesProtection.Protect(privateText)!;
        Check(encrypted.StartsWith("dpapi:", StringComparison.Ordinal) && !encrypted.Contains("Example test secret") &&
              ShortcutNotesProtection.Unprotect(encrypted) == privateText,
              "Windows DPAPI encrypts and restores multiline private notes");
        Check(ShortcutNotesProtection.Protect("") is null && ShortcutNotesProtection.Unprotect(null) == "",
              "Empty notes have no encrypted payload");
        var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Notes", "", "https://example.com", null,
            ProtectedNotes: encrypted);
        var editor = new EntryEditor(ShortcutKind.Websites, entry, Array.Empty<ShortcutGroup>());
        var notes = LogicalDescendants(editor).OfType<TextBox>().Single(x => x.Name == "ShortcutNotesBox");
        var toggle = LogicalDescendants(editor).OfType<Button>().Single(x => x.Name == "ShortcutNotesToggle");
        Check(notes.Visibility == Visibility.Collapsed && notes.Text.Length == 0,
              "Private notes are hidden and not decrypted when opening the editor");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(notes.Visibility == Visibility.Visible && notes.Text.Replace("\r\n", "\n") == privateText.Replace("\r\n", "\n"),
              "Show notes decrypts the saved text only on demand");
        notes.Text = "  Edited test note\nsecond line  ";
        var save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && editor.Result is not null &&
              ShortcutNotesProtection.Unprotect(editor.Result.ProtectedNotes).Replace("\r\n", "\n") == "  Edited test note\nsecond line  ",
              "Saving the editor encrypts the edited text without trimming it");
        var store = new ShortcutStore(Path.Combine(root, "private-notes.db"));
        store.Save(LauncherState.Empty.SaveShortcut(editor.Result!));
        var archive = Path.Combine(root, "private-notes.json");
        ShortcutExchange.Export(archive, store.Load(), new LauncherSettings());
        Check(!File.ReadAllText(archive).Contains("Edited test note", StringComparison.Ordinal) &&
              ShortcutNotesProtection.Unprotect(ShortcutExchange.Import(archive).Data.Shortcuts.Single().ProtectedNotes).Replace("\r\n", "\n")
                  == "  Edited test note\nsecond line  ",
              "Database and archive store encrypted notes, not plaintext");
        var unavailable = entry with { ProtectedNotes = "dpapi:invalid" };
        editor = new EntryEditor(ShortcutKind.Websites, unavailable, Array.Empty<ShortcutGroup>());
        toggle = LogicalDescendants(editor).OfType<Button>().Single(x => x.Name == "ShortcutNotesToggle");
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        save = LogicalDescendants(editor).OfType<Button>().Single(x => Equals(x.Content, "Save"));
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
        Check(editor.ShowDialog() == true && editor.Result?.ProtectedNotes == unavailable.ProtectedNotes,
              "Undecryptable notes are preserved when other shortcut fields are saved");
    }

    private static void CheckPowerMenu(string root)
    {
        // Never run real power/session commands in automated tests.
        var requests = new List<SystemPowerAction>();
        var confirmations = new List<string>();
        var errors = new List<string>();
        var approve = false;
        var fail = false;
        TaskCompletionSource<bool>? pending = null;
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "power-menu.db")),
            new SettingsStore(Path.Combine(root, "power-menu-settings.json")));
        using var window = new MainWindow(model, launch: _ => throw new InvalidOperationException("Unexpected shortcut launch"),
            showError: errors.Add,
            executePowerAction: action =>
            {
                requests.Add(action);
                return fail ? Task.FromException(new InvalidOperationException("Windows denied the request")) :
                    pending?.Task ?? Task.CompletedTask;
            },
            confirmPowerAction: message => { confirmations.Add(message); return approve; })
        {
            ShowActivated = false, Left = -10000, Top = -10000
        };
        window.Show();
        window.UpdateLayout();
        PumpBindings();
        var button = (Button)window.FindName("PowerButton");
        var zoom = (TextBlock)window.FindName("FooterKeyboardHint");
        var layout = (FrameworkElement)window.Content;
        var menu = button.ContextMenu;
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Check(button.IsVisible && button.TranslatePoint(new Point(), layout).X >=
              zoom.TranslatePoint(new Point(), layout).X + zoom.ActualWidth &&
              System.Windows.Automation.AutomationProperties.GetName(button) == "Power and user session",
              "Power button is visible and accessible immediately to the right of Zoom");
        Check(items.Select(x => x.Header as string).SequenceEqual(
              new[] { "Shut down", "Restart", "Sleep", "Hibernate", "Switch user", "Sign out" }) &&
              items.Select(x => (SystemPowerAction)Enum.Parse(typeof(SystemPowerAction), (string)x.Tag))
                  .SequenceEqual(Enum.GetValues<SystemPowerAction>()),
              "Power menu exposes exactly the six requested Windows actions");

        foreach (var theme in new[] { LauncherTheme.Light, LauncherTheme.Dark })
        {
            ThemeManager.Apply(theme);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpBindings();
            Check(menu.IsOpen && ReferenceEquals(menu.PlacementTarget, button) &&
                  menu.Placement == System.Windows.Controls.Primitives.PlacementMode.Top,
                  theme + " power menu opens above the footer button");
            Check(ColorOf(menu.Background) == ColorOf((Brush)window.FindResource("InputSurface")) &&
                  Contrast(ColorOf(items[0].Foreground), ColorOf(menu.Background)) >= 4.5,
                  theme + " power menu has themed, readable foreground and background");
            menu.IsOpen = false;
        }

        foreach (var action in new[] { SystemPowerAction.ShutDown, SystemPowerAction.Restart, SystemPowerAction.SignOut })
        {
            var item = items.Single(x => Equals(x.Tag, action.ToString()));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(window.IsVisible && requests.Count == 0 &&
                  confirmations[^1].Contains("Save", StringComparison.Ordinal),
                  action + " is cancelled safely without sending a Windows request");
        }
        Check(confirmations.Count == 3, "Exactly the three destructive actions require confirmation");
        approve = true;
        foreach (var action in Enum.GetValues<SystemPowerAction>())
        {
            if (!window.IsVisible) window.Show();
            var before = requests.Count;
            var item = items.Single(x => Equals(x.Tag, action.ToString()));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(requests.Count == before + 1 && requests[^1] == action && !window.IsVisible,
                  action + " menu item dispatches its own action once and hides after acceptance");
        }
        Check(confirmations.Count == 6, "Sleep, Hibernate and Switch user do not prompt for destructive confirmation");

        window.Show();
        fail = true;
        Check(!window.TryExecutePowerActionAsync(SystemPowerAction.Hibernate).GetAwaiter().GetResult() &&
              window.IsVisible && button.IsEnabled && errors.Count == 1 &&
              errors[0].Contains("Windows denied the request", StringComparison.Ordinal),
              "A failed power action reports the error and keeps the launcher usable");
        fail = false;
        pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = window.TryExecutePowerActionAsync(SystemPowerAction.Sleep);
        Check(!operation.IsCompleted && !button.IsEnabled &&
              !window.TryExecutePowerActionAsync(SystemPowerAction.Restart).GetAwaiter().GetResult(),
              "An in-progress power request blocks duplicate actions without blocking the dispatcher");
        pending.SetResult(true);
        PumpUntil(() => operation.IsCompleted);
        Check(operation.GetAwaiter().GetResult() && !window.IsVisible && button.IsEnabled,
              "Asynchronous completion hides the launcher and restores the power button");

        // Test the production command mapping without starting a process.
        foreach (var (action, expected) in new[]
        {
            (SystemPowerAction.ShutDown, new[] { "/s", "/t", "0" }),
            (SystemPowerAction.Restart, new[] { "/r", "/t", "0" }),
            (SystemPowerAction.SignOut, new[] { "/l" })
        })
        {
            var plan = WindowsPowerActions.CreateShutdownStartInfo(action)!;
            Check(plan.FileName == Path.Combine(Environment.SystemDirectory, "shutdown.exe") &&
                  !plan.UseShellExecute && plan.CreateNoWindow && plan.ArgumentList.SequenceEqual(expected),
                  action + " uses the absolute Windows executable, exact local arguments and no force flag");
        }
        foreach (var action in new[] { SystemPowerAction.Sleep, SystemPowerAction.Hibernate, SystemPowerAction.SwitchUser })
            Check(WindowsPowerActions.CreateShutdownStartInfo(action) is null,
                  action + " uses a dedicated native operation rather than a shutdown/logoff command");
    }

    private static void CheckRenderedLibrary(string root)
    {
        var model = new MainViewModel(new ShortcutStore(Path.Combine(root, "preview.db")),
            new SettingsStore(Path.Combine(root, "preview-settings.json")));
        model.SelectedTab = 3;
        var development = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Development");
        var utilities = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Utilities");
        var nested = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Applications, "Diagnostics", ParentId: utilities.Id);
        model.SaveGroup(development);
        var sys = Environment.SystemDirectory;
        string Add(string name, string file, string description, Guid? parent)
        {
            var id = Guid.NewGuid();
            model.SaveShortcut(new Shortcut(id, ShortcutKind.Applications, name, description, Path.Combine(sys, file), parent));
            return id.ToString();
        }
        var first = Guid.Parse(Add("Command Prompt", "cmd.exe", "Command-line tools", development.Id));
        var second = Guid.Parse(Add("Notepad", "notepad.exe", "Quick notes and source files", development.Id));
        Add("PowerShell", @"WindowsPowerShell\v1.0\powershell.exe", "Scripts and automation", development.Id);
        Add("Registry Editor", "regedit.exe", "", development.Id);
        Add("Task Manager", "Taskmgr.exe", "Processes and performance", development.Id);
        Add("File Explorer", "explorer.exe", "Browse folders", development.Id);
        model.SaveGroup(utilities);
        Add("Calculator", "calc.exe", "Quick calculations", utilities.Id);
        Add("Paint", "mspaint.exe", "Edit screenshots", utilities.Id);
        model.SaveGroup(nested);
        Add("Event Viewer", "eventvwr.exe", "Inspect Windows events", nested.Id);
        Add("System Information", "msinfo32.exe", "Hardware and system details", nested.Id);
        Add("Resource Monitor", "resmon.exe", "Live resource usage", nested.Id);
        model.SelectedRow = model.VisibleRows.Single(x => x.Id == second);

        using var preview = new MainWindow(model);
        var rootVisual = (FrameworkElement)preview.Content;
        var library = (ListBox)preview.FindName("LibraryList");
        var output = Environment.GetEnvironmentVariable("BADWOLF_UI_PREVIEW_DIR");

        void LayoutAndRender(int width, int height, string filename)
        {
            rootVisual.Measure(new Size(width, height));
            rootVisual.Arrange(new Rect(0, 0, width, height));
            rootVisual.UpdateLayout();
            PumpBindings();
            rootVisual.UpdateLayout();
            var a = library.ItemContainerGenerator.ContainerFromItem(model.VisibleRows.Single(x => x.Id == first)) as ListBoxItem;
            var b = library.ItemContainerGenerator.ContainerFromItem(model.VisibleRows.Single(x => x.Id == second)) as ListBoxItem;
            Check(a is not null && b is not null, "Rendered library realizes its shortcut cards");
            var pa = a!.TranslatePoint(new Point(), rootVisual);
            var pb = b!.TranslatePoint(new Point(), rootVisual);
            Check(pb.X > pa.X && Math.Abs(pb.Y - pa.Y) < 1,
                  $"Rendered {width}px library places sibling shortcuts side by side");
            Check(b.IsSelected, "Rendered library retains selected card");
            var launchHint = (TextBlock)preview.FindName("FooterLaunchHint");
            var keyboardHint = (TextBlock)preview.FindName("FooterKeyboardHint");
            var leftEdge = launchHint.TranslatePoint(new Point(), rootVisual).X;
            var rightEdge = keyboardHint.TranslatePoint(new Point(), rootVisual).X;
            Check(leftEdge + launchHint.ActualWidth + 16 <= rightEdge &&
                  launchHint.ActualHeight >= 16 && keyboardHint.ActualHeight >= 16,
                  $"Rendered {width}px footer keeps launch and keyboard hints separate");

            var powerButton = (Button)preview.FindName("PowerButton");
            var powerEdge = powerButton.TranslatePoint(new Point(), rootVisual).X;
            Check(powerEdge >= rightEdge + keyboardHint.ActualWidth &&
                  powerEdge + powerButton.ActualWidth <= width &&
                  powerButton.ActualWidth >= 28,
                  $"Rendered {width}px footer keeps the power button to the right of Zoom");

            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(rootVisual);
            Check(bitmap.PixelWidth == width && bitmap.PixelHeight == height, "WPF library renders to a bitmap at the requested size");
            if (!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, filename));
                encoder.Save(stream);
            }
        }

        ThemeManager.Apply(LauncherTheme.Light);
        LayoutAndRender(1440, 900, "launcher-light-wide.png");
        LayoutAndRender(900, 700, "launcher-light-compact.png");
        ThemeManager.Apply(LauncherTheme.Dark);
        LayoutAndRender(1440, 900, "launcher-dark-wide.png");
        LayoutAndRender(900, 700, "launcher-dark-compact.png");

        preview.TryZoomWheel(-240, ModifierKeys.Control);
        rootVisual.Measure(new Size(900, 700));
        rootVisual.Arrange(new Rect(0, 0, 900, 700));
        rootVisual.UpdateLayout();
        Check(Math.Abs(rootVisual.LayoutTransform.Value.M11 - 0.8) < 0.0001 &&
              library.ActualHeight > 0, "Rendered compact library uses 80 percent layout scaling");
        preview.TryZoomWheel(720, ModifierKeys.Control);
        rootVisual.Measure(new Size(1440, 900));
        rootVisual.Arrange(new Rect(0, 0, 1440, 900));
        rootVisual.UpdateLayout();
        PumpBindings();
        rootVisual.UpdateLayout();
        Check(Math.Abs(rootVisual.LayoutTransform.Value.M11 - 1.4) < 0.0001 &&
              library.ActualHeight > 0, "Zoomed-in library reflows and preserves a visible card viewport");
        preview.ResetZoom();

        model.SelectedTab = 0;
        rootVisual.Measure(new Size(1440, 900));
        rootVisual.Arrange(new Rect(0, 0, 1440, 900));
        PumpBindings();
        rootVisual.UpdateLayout();
        var header = (FrameworkElement)preview.FindName("HeaderBand");
        var toolbar = (FrameworkElement)preview.FindName("ActionToolbar");
        var topControls = (FrameworkElement)preview.FindName("TopControls");
        var add = (Button)preview.FindName("AddShortcutButton");
        Console.WriteLine($"Compact chrome (1440x900): header={header.ActualHeight}, toolbar={toolbar.ActualHeight}, total={topControls.ActualHeight}");
        Check(header.ActualHeight > 0 && header.ActualHeight <= 48, "Wide header fits within 48 DIPs at 100 percent");
        Check(toolbar.ActualHeight > 0 && toolbar.ActualHeight <= 75 && topControls.ActualHeight <= 165,
              "Folder toolbar and navigation preserve vertical library space");
        Check(add.ActualHeight > 0 && add.ActualHeight <= 31 && library.ActualHeight > 600,
              "Compact action buttons leave a large library viewport");
    }

    private static void CheckAdaptiveLayout()
    {
        var group = Guid.NewGuid();
        var nested = Guid.NewGuid();
        var items = new[]
        {
            new AdaptiveLibraryPanel.ItemLayout(true, 0, null),
            new AdaptiveLibraryPanel.ItemLayout(false, 1, group),
            new AdaptiveLibraryPanel.ItemLayout(false, 1, group),
            new AdaptiveLibraryPanel.ItemLayout(false, 1, group),
            new AdaptiveLibraryPanel.ItemLayout(true, 1, group),
            new AdaptiveLibraryPanel.ItemLayout(false, 2, nested),
            new AdaptiveLibraryPanel.ItemLayout(false, 1, group),
            new AdaptiveLibraryPanel.ItemLayout(false, 0, null)
        };
        var wide = AdaptiveLibraryPanel.CalculateSlots(1200, items);
        Check(wide[0].Width == 1200 && wide[0].Height == AdaptiveLibraryPanel.GroupHeight,
              "Group heading spans the available width");
        Check(wide[1].Y == wide[2].Y && wide[2].Y == wide[3].Y &&
              wide[1].X < wide[2].X && wide[2].X < wide[3].X,
              "Wide screen fits several shortcut cards on one row");
        Check(wide[4].Y > wide[3].Y && wide[4].Width > wide[3].Width,
              "Nested group starts a full-width header below cards");
        Check(wide[5].X > wide[1].X && wide[6].Y > wide[5].Y && wide[7].Y > wide[6].Y && wide[7].X == 0,
              "Nested and parent shortcut sections remain visually separated");
        var narrow = AdaptiveLibraryPanel.CalculateSlots(360, items);
        Check(narrow[2].Y > narrow[1].Y && narrow[1].Width >= AdaptiveLibraryPanel.MinimumCardWidth,
              "Narrow viewport reflows to one column");
        var deep = AdaptiveLibraryPanel.CalculateSlots(300, new[] { new AdaptiveLibraryPanel.ItemLayout(false, 64, group) });
        Check(deep[0].Width >= AdaptiveLibraryPanel.MinimumCardWidth && deep[0].Right <= 300,
              "Deep nesting does not squeeze cards beyond the viewport");
        Check(wide.All(x => x.Right <= 1200.001) && narrow.All(x => x.Right <= 360.001),
              "Responsive cards stay within the available width");

        Check(MainWindow.GetDropPlacement(false, new Point(15, 70), 240, 84) == DropPlacement.Before &&
              MainWindow.GetDropPlacement(false, new Point(200, 5), 240, 84) == DropPlacement.After,
              "Card reorder uses left and right drop regions");
        Check(MainWindow.GetDropPlacement(true, new Point(200, 5), 800, 48) == DropPlacement.Before &&
              MainWindow.GetDropPlacement(true, new Point(200, 24), 800, 48) == DropPlacement.Inside &&
              MainWindow.GetDropPlacement(true, new Point(200, 43), 800, 48) == DropPlacement.After,
              "Group drop retains upper, middle and lower regions");
    }

    private static bool SameIconPixels(System.Windows.Media.Imaging.BitmapSource a,
        System.Windows.Media.Imaging.BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return false;
        static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource source)
        {
            var bitmap = new System.Windows.Media.Imaging.FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            var stride = bitmap.PixelWidth * 4;
            var bytes = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(bytes, stride, 0);
            return bytes;
        }
        return Pixels(a).SequenceEqual(Pixels(b));
    }

    private static void PumpUntil(Func<bool> condition)
    {
        if (condition()) return;
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (condition() || deadline.Elapsed >= TimeSpan.FromSeconds(20)) frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(condition(), "The asynchronous WPF operation completed within the test deadline");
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

