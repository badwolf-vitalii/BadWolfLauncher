using System;
using System.IO;
using System.Linq;
using System.Text;
using BadWolfLauncher.Core;
using BadWolfLauncher.Services;
using Microsoft.Win32;
using System.Runtime.Versioning;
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

    var settingsPath = Path.Combine(root, "settings.json");
    var settingsStore = new SettingsStore(settingsPath);
    Check(settingsStore.Load().Hotkey.Key == "Space", "Default hotkey");
    Check(settingsStore.Load().StartWithWindows, "Automatic startup enabled by default");
    File.WriteAllText(settingsPath, "{}");
    Check(settingsStore.Load().StartWithWindows, "Existing settings default to startup enabled");
    var settings = new LauncherSettings { StartWithWindows = false, Hotkey = new() { Key = "F8", Alt = false, Shift = true } };
    settings.ProgramPaths[LaunchMode.Firefox] = exe;
    settingsStore.Save(settings);
    Check(settingsStore.Load().Hotkey == settings.Hotkey &&
        settingsStore.Load().ProgramPaths[LaunchMode.Firefox] == exe, "Settings persistence");
    Check(!settingsStore.Load().StartWithWindows, "Disabled startup survives settings reload");
    settingsStore.Save(settings with { StartWithWindows = true });
    Check(settingsStore.Load().StartWithWindows, "Re-enabled startup survives settings reload");

    if (OperatingSystem.IsWindows())
        CheckWindowsStartup(exe);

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

[SupportedOSPlatform("windows")]
static void CheckWindowsStartup(string executable)
{
    // Do not write to the real Windows Run key, even when tests run on a developer PC.
    var testKey = @"Software\BadWolfLauncher.SmokeTests-" + Guid.NewGuid().ToString("N");
    try
    {
        var startup = new WindowsStartup(testKey, () => executable);
        startup.SetEnabled(false);
        Check(startup.ReadRegistration() is null, "Disabling an absent startup registration is safe");
        startup.SetEnabled(true);
        var enabled = startup.ReadRegistration();
        Check(enabled is not null && enabled.Value as string == "\"" + executable + "\"" &&
              enabled.Kind == RegistryValueKind.String, "Startup registration quotes executable path");
        startup.SetEnabled(true);
        Check(startup.ReadRegistration() == enabled, "Startup enable is idempotent");
        using (var key = Registry.CurrentUser.OpenSubKey(testKey, writable: true)!)
            key.SetValue("OtherProgram", "unrelated");
        startup.SetEnabled(false);
        startup.SetEnabled(false);
        Check(startup.ReadRegistration() is null, "Startup disable removes only our registration");
        using (var key = Registry.CurrentUser.OpenSubKey(testKey)!)
            Check(key.GetValue("OtherProgram") as string == "unrelated", "Other registry values are preserved");
        startup.RestoreRegistration(enabled);
        Check(startup.ReadRegistration() == enabled, "Previous startup registration can be restored");
        startup.RestoreRegistration(null);
        Check(startup.ReadRegistration() is null, "Absent startup registration can be restored");
        var missingExecutable = new WindowsStartup(testKey, () => executable + ".missing");
        var rejected = false;
        try { missingExecutable.SetEnabled(true); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "Missing executable cannot be registered for startup");
        Check(missingExecutable.ReadRegistration() is null, "Failed startup enable leaves registration unchanged");
    }
    finally
    {
        Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
    }
}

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
