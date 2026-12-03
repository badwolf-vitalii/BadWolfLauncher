using System;
using System.IO;
using System.Linq;
using System.Text;
using BadWolfLauncher.Core;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "BadWolfLauncher-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var store = new ShortcutStore(Path.Combine(root, "shortcuts.db"));
    Check(store.Load().Shortcuts.Count == 0, "Empty database");
    using (var connection = new SqliteConnection("Data Source=:memory:"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        var version = Version.Parse((string)command.ExecuteScalar()!);
        Check(version >= new Version(3, 50, 2), $"Patched native SQLite version ({version})");
    }
    var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Work", false);
    var file = Path.Combine(root, "file with spaces.txt");
    File.WriteAllText(file, "test");
    var exe = Path.Combine(root, "app.exe");
    File.WriteAllText(exe, "");
    var folder = Path.Combine(root, "O'Brien & data");
    Directory.CreateDirectory(folder);
    var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Documents", "Short description", folder, group.Id);
    var fileEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Source", "", file, null);
    var webEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Website", "", "https://example.com", null);
    var appEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "App", "", exe, null);
    var state = LauncherState.Empty.SaveGroup(group).SaveShortcut(entry).SaveShortcut(fileEntry)
        .SaveShortcut(webEntry).SaveShortcut(appEntry);
    store.Save(state);
    var loaded = new ShortcutStore(Path.Combine(root, "shortcuts.db")).Load();
    Check(loaded.Groups.Single() == group, "Group persistence");
    Check(loaded.Shortcuts.Single(x => x.Id == entry.Id) == entry, "Description and shortcut persistence");
    Check(loaded.Filter(ShortcutKind.Folders, "DOC").Single() == entry, "Name filter and category isolation");
    Check(!loaded.Filter(ShortcutKind.Folders, "description").Any(), "Filter only by name");
    Throws<InvalidOperationException>(() => store.Save(state.SaveShortcut(fileEntry with { GroupId = group.Id })));
    Check(store.Load().Shortcuts.Count == 4, "Invalid write leaves database intact");
    store.Save(loaded.RemoveGroup(group.Id));
    Check(store.Load().Groups.Count == 0 && store.Load().Shortcuts.Count == 4 &&
        store.Load().Shortcuts.All(x => x.GroupId == null), "Delete group retains entries");
    store.Save(store.Load().RemoveShortcut(entry.Id));
    Check(Directory.Exists(folder) && store.Load().Shortcuts.Count == 3, "Delete shortcut only");

    var settingsStore = new SettingsStore(Path.Combine(root, "settings.json"));
    Check(settingsStore.Load().Hotkey.Key == "Space", "Default hotkey");
    var settings = new LauncherSettings { Hotkey = new() { Key = "F8", Alt = false, Shift = true } };
    settings.ProgramPaths[LaunchMode.Firefox] = exe;
    settingsStore.Save(settings);
    Check(settingsStore.Load().Hotkey == settings.Hotkey &&
        settingsStore.Load().ProgramPaths[LaunchMode.Firefox] == exe, "Settings persistence");

    var planner = new LaunchPlanner(new FakeResolver());
    Check(!planner.Create(entry, LaunchMode.Explorer, true).Elevated, "Explorer elevation exception");
    Check(planner.Create(entry, LaunchMode.TotalCommander, true).Elevated, "Elevated folder launch");
    var cmd = planner.Create(entry, LaunchMode.Cmd, true);
    Check(cmd.Elevated && cmd.RawArguments!.Contains("\"" + folder + "\""), "Quoted CMD directory");
    var ps = planner.Create(entry, LaunchMode.PowerShell, true);
    Check(Encoding.Unicode.GetString(Convert.FromBase64String(ps.Arguments.Last())).Contains("O''Brien & data"),
        "PowerShell literal path escaping");
    Check(planner.Create(fileEntry, LaunchMode.Default, false).FileName == file, "Default association");
    Check(planner.Create(fileEntry, LaunchMode.Default, true).Elevated, "Elevated default association");
    Check(planner.Create(fileEntry, LaunchMode.NotepadPlusPlus, true).Arguments.Contains("-multiInst"), "Elevated Notepad++ instance");
    Check(planner.Create(appEntry, LaunchMode.Default, true).Elevated, "Application elevation");
    Check(planner.Create(webEntry, LaunchMode.Default, false).FileName == webEntry.Target, "Website launch");
    Throws<InvalidOperationException>(() => planner.Create(webEntry, LaunchMode.Default, true));
    Throws<ArgumentException>(() => LaunchPlanner.ValidateTarget(ShortcutKind.Websites, "file:///test"));
    Throws<FileNotFoundException>(() => planner.Create(fileEntry with { Target = file + ".missing" }, LaunchMode.Default, false));
    Console.WriteLine("All BadWolfLauncher smoke tests passed.");
}
finally { Directory.Delete(root, true); }

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("Test failed: " + name);
    Console.WriteLine("PASS: " + name);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { Console.WriteLine("PASS: expected " + typeof(T).Name); return; }
    throw new Exception("Expected " + typeof(T).Name);
}

sealed class FakeResolver : IProgramResolver
{
    public string Resolve(LaunchMode mode) => mode.ToString();
    public LaunchPlan ResolveElevatedAssociation(string file) => new("Associated.exe", new[] { file }, null, true);
}
