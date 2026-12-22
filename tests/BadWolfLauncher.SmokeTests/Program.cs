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
    var notesPath = Path.Combine(root, "daily-notes.json");
    var daily = new DailyNotesStore(notesPath);
    var noteDate = new DateOnly(2026, 12, 21);
    Check(daily.Load().Count == 0, "Daily notes start empty");
    daily.Save(new System.Collections.Generic.Dictionary<DateOnly, System.Collections.Generic.List<DailyNote>>
    {
        [noteDate] = new() { new("First line\nSecond line", "2h 30m"), new("", "15m"), new(" ", "") },
        [noteDate.AddDays(1)] = new() { new("", "") }
    });
    var savedNotes = daily.Load();
    Check(savedNotes.Count == 1 && savedNotes[noteDate].SequenceEqual(new[] { new DailyNote("First line\nSecond line", "2h 30m"), new DailyNote("", "15m") }),
        "Daily notes persist by date, including time-only notes, excluding empty drafts");
    savedNotes[noteDate].Clear();
    daily.Save(savedNotes);
    Check(daily.Load().Count == 0, "Deleting the last note removes its date from the archive");
    foreach (var valid in new[] { "", "15m", "4h", "2h 30m", "3d", "1w", "1w 2d 3h 4m" })
        Check(JiraNoteDuration.IsValid(valid), "Accept Jira duration " + valid);
    foreach (var invalid in new[] { "15", "w", "-2h", "3x", "2m 1h", "1h 2h", "1.5h" })
        Check(!JiraNoteDuration.IsValid(invalid), "Reject invalid Jira duration " + invalid);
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
    Check(loaded.Filter(ShortcutKind.Folders, "  DESCRIPTION  ").Single() == entry, "Description filter is case-insensitive and trims whitespace");
    Check(!loaded.Filter(ShortcutKind.Files, "description").Any(), "Description filter remains scoped to the current tab");
    Throws<InvalidOperationException>(() => store.Save(state.SaveShortcut(fileEntry with { GroupId = group.Id })));
    Check(store.Load().Shortcuts.Count == 4, "Invalid write leaves database intact");
    store.Save(loaded.RemoveGroup(group.Id));
    Check(store.Load().Groups.Count == 0 && store.Load().Shortcuts.Count == 4 &&
        store.Load().Shortcuts.All(x => x.GroupId == null), "Delete group retains entries");
    store.Save(store.Load().RemoveShortcut(entry.Id));
    Check(Directory.Exists(folder) && store.Load().Shortcuts.Count == 3, "Delete shortcut only");

    CheckHierarchy(root, folder, file);
    CheckLegacyMigration(root, folder);
    CheckLaunchPreferences(root, folder, file, exe);
    CheckApplicationArguments(root, exe, file);
    CheckGitExtensions(root);
    CheckSettingsArchive(root, exe);
    CheckRecentLaunchOrder(root, folder, file, exe);
    CheckTags(root, folder, file);
    CheckProtectedNotes(root);
    CheckWatchedProcesses(root);

    var settingsPath = Path.Combine(root, "settings.json");
    var settingsStore = new SettingsStore(settingsPath);
    Check(settingsStore.Load().Hotkey.Key == "Space", "Default hotkey");
    Check(settingsStore.Load().Theme == LauncherTheme.Dark, "Dark appearance is enabled by default");
    Check(settingsStore.Load().ZoomPercent == 100, "Default interface scale is 100 percent");
    Check(settingsStore.Load().BackgroundTransparencyPercent == 0, "Default background is opaque");
    Check(!settingsStore.Load().AllowBackgroundClickThrough, "Click-through is opt-in");
    Check(settingsStore.Load().EnableModifierHotkey, "Ctrl+Alt+Win enabled by default");
    Check(settingsStore.Load().StartWithWindows, "Automatic startup enabled by default");
    Check(!settingsStore.Load().HideOnAltTab, "Alt+Tab hiding is opt-in");
    File.WriteAllText(settingsPath, "{}");
    Check(settingsStore.Load().Theme == LauncherTheme.Dark, "Existing settings without appearance use Dark");
    Check(settingsStore.Load().ZoomPercent == LauncherZoom.Default, "Historic settings without zoom retain normal size");
    Check(settingsStore.Load().BackgroundTransparencyPercent == 0, "Historic settings without transparency retain the opaque background");
    Check(!settingsStore.Load().AllowBackgroundClickThrough, "Older settings default to click-through disabled");
    foreach (var invalidTransparency in new[] { -1, 101 })
    {
        File.WriteAllText(settingsPath, $"{{\"BackgroundTransparencyPercent\":{invalidTransparency}}}");
        Throws<InvalidDataException>(() => settingsStore.Load());
    }
    File.WriteAllText(settingsPath, "{\"ZoomPercent\":999}");
    Throws<InvalidDataException>(() => settingsStore.Load());
    File.WriteAllText(settingsPath, "{}");
    Check(settingsStore.Load().StartWithWindows, "Existing settings default to startup enabled");
    Check(settingsStore.Load().EnableModifierHotkey, "Existing settings enable the additional modifier hotkey");
    Check(!settingsStore.Load().HideOnAltTab, "Older settings preserve the existing Alt+Tab behavior");
    var settings = new LauncherSettings { StartWithWindows = false, Hotkey = new() { Key = "F8", Alt = false, Shift = true } };
    settings.ProgramPaths[LaunchMode.Firefox] = exe;
    settings.ProgramPaths[LaunchMode.GitExtensions] = exe;
    settings = settings with { Theme = LauncherTheme.Light, ZoomPercent = 130, BackgroundTransparencyPercent = 37 };
    settingsStore.Save(settings);
    Check(settingsStore.Load().Hotkey == settings.Hotkey &&
        settingsStore.Load().ProgramPaths[LaunchMode.Firefox] == exe, "Settings persistence");
    Check(!settingsStore.Load().StartWithWindows, "Disabled startup survives settings reload");
    Check(settingsStore.Load().ZoomPercent == 130, "Interface scale persists independently of theme and hotkeys");
    Check(settingsStore.Load().BackgroundTransparencyPercent == 37, "Background transparency persists as an independent setting");
    foreach (var transparency in new[] { 0, 100 })
    {
        settingsStore.Save(settings with { BackgroundTransparencyPercent = transparency });
        Check(settingsStore.Load().BackgroundTransparencyPercent == transparency, "Transparency endpoint round-trips: " + transparency);
    }
    settingsStore.Save(settings with { BackgroundTransparencyPercent = 100, AllowBackgroundClickThrough = true });
    Check(settingsStore.Load().AllowBackgroundClickThrough &&
          settingsStore.Load().BackgroundTransparencyPercent == 100, "Click-through preference survives restart");
    Check(LauncherBackgroundTransparency.AllowsClickThrough(100, true) &&
          !LauncherBackgroundTransparency.AllowsClickThrough(100, false) &&
          !LauncherBackgroundTransparency.AllowsClickThrough(99, true) &&
          !LauncherBackgroundTransparency.AllowsClickThrough(0, true),
          "Click-through requires both maximum transparency and explicit opt-in");
    Check(LauncherZoom.IsValid(LauncherZoom.Minimum) && LauncherZoom.IsValid(LauncherZoom.Maximum) &&
          !LauncherZoom.IsValid(LauncherZoom.Minimum - 1) && !LauncherZoom.IsValid(105),
          "Interface scale has bounded ten-percent increments");
    Check(settingsStore.Load().Theme == LauncherTheme.Light &&
          settingsStore.Load().ProgramPaths[LaunchMode.GitExtensions] == exe, "Theme choice and Git Extensions path persist");
    settingsStore.Save(settings with { Theme = LauncherTheme.Dark });
    Check(settingsStore.Load().Theme == LauncherTheme.Dark, "Dark theme preference survives restart");
    settingsStore.Save(settings with { StartWithWindows = true, EnableModifierHotkey = false });
    Check(settingsStore.Load().StartWithWindows, "Re-enabled startup survives settings reload");
    Check(!settingsStore.Load().EnableModifierHotkey, "Disabled modifier hotkey survives settings reload");
    settingsStore.Save(settings with { EnableModifierHotkey = true, HideOnAltTab = true });
    Check(settingsStore.Load().HideOnAltTab, "Alt+Tab hiding survives reload");
    settingsStore.Save(settings with { HideOnAltTab = false });
    Check(!settingsStore.Load().HideOnAltTab, "Alt+Tab hiding can be disabled again");
    Check(settingsStore.Load().EnableModifierHotkey && settingsStore.Load().Hotkey == settings.Hotkey,
          "Additional hotkey can be enabled without changing the configured shortcut");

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

static void CheckGitExtensions(string root)
{
    var planner = new LaunchPlanner(new FakeResolver());
    var ordinary = Path.Combine(root, "Ordinary folder");
    Directory.CreateDirectory(ordinary);
    var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Repository", "", ordinary, null,
        PreferredMode: LaunchMode.GitExtensions);
    Check(LaunchModes.IsAllowed(ShortcutKind.Folders, LaunchMode.GitExtensions) &&
          !LaunchModes.IsAllowed(ShortcutKind.Files, LaunchMode.GitExtensions) &&
          (int)LaunchMode.VisualStudio == 7, "New folder mode preserves existing numeric modes");
    foreach (var elevated in new[] { false, true })
    {
        var fallback = planner.Create(entry, elevated);
        Check(fallback == planner.Create(entry, LaunchMode.Explorer, elevated) ||
              (fallback.FileName == "Explorer" && fallback.Arguments.SequenceEqual(new[] { ordinary }) && !fallback.Elevated),
              "A non-repository folder uses ordinary Explorer regardless of elevation");
    }

    static void InitMetadata(string path)
    {
        Directory.CreateDirectory(Path.Combine(path, "objects"));
        Directory.CreateDirectory(Path.Combine(path, "refs", "heads"));
        File.WriteAllText(Path.Combine(path, "HEAD"), "ref: refs/heads/main\n");
    }
    var repository = Path.Combine(root, "Repository with spaces");
    var git = Path.Combine(repository, ".git");
    InitMetadata(git);
    var nested = Path.Combine(repository, "src", "project");
    Directory.CreateDirectory(nested);
    foreach (var target in new[] { repository, nested })
        foreach (var elevated in new[] { false, true })
        {
            var plan = planner.Create(entry with { Target = target }, elevated);
            Check(plan.FileName == "GitExtensions" && plan.Arguments.SequenceEqual(new[] { "browse", repository }) &&
                  plan.WorkingDirectory == repository && plan.Elevated == elevated && plan.RawArguments is null,
                  "Repository opens in Git Extensions browse mode with correctly separated path and elevation");
        }
    var worktree = Path.Combine(root, "Linked worktree");
    var metadata = Path.Combine(git, "worktrees", "linked");
    Directory.CreateDirectory(worktree);
    Directory.CreateDirectory(metadata);
    File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: " + metadata + "\n");
    File.WriteAllText(Path.Combine(metadata, "HEAD"), "ref: refs/heads/test\n");
    File.WriteAllText(Path.Combine(metadata, "commondir"), "../..\n");
    Check(planner.Create(entry with { Target = worktree }, false).Arguments.Last() == worktree,
          "Linked worktree with gitdir and commondir is recognized");
    var submodule = Path.Combine(repository, "module");
    var moduleMetadata = Path.Combine(git, "modules", "module");
    Directory.CreateDirectory(submodule);
    InitMetadata(moduleMetadata);
    File.WriteAllText(Path.Combine(submodule, ".git"), "gitdir: ../.git/modules/module\n");
    Check(planner.Create(entry with { Target = submodule }, false).Arguments.Last() == submodule,
          "Relative gitdir file selects the nearest submodule root");
    var bare = Path.Combine(root, "bare.git");
    InitMetadata(bare);
    Check(planner.Create(entry with { Target = bare }, false).Arguments.Last() == bare,
          "Bare repository layout is recognized");
    File.WriteAllText(Path.Combine(ordinary, ".git"), "gitdir: missing\n");
    Check(planner.Create(entry, false).FileName == "Explorer", "Broken gitdir pointer falls back to Explorer");
    File.Delete(Path.Combine(ordinary, ".git"));
    Directory.CreateDirectory(Path.Combine(ordinary, ".git"));
    Check(planner.Create(entry, false).FileName == "Explorer", "Empty .git directory is not a repository");
    var db = new ShortcutStore(Path.Combine(root, "git-extensions.db"));
    db.Save(LauncherState.Empty.SaveShortcut(entry with { Target = repository }));
    Check(db.Load().Shortcuts.Single().PreferredMode == LaunchMode.GitExtensions,
          "Git Extensions preference persists in SQLite");
    var archive = Path.Combine(root, "git-extensions.json");
    ShortcutExchange.Export(archive, db.Load(), new LauncherSettings());
    Check(ShortcutExchange.Import(archive).Data.Shortcuts.Single().PreferredMode == LaunchMode.GitExtensions,
          "Git Extensions preference survives export and import");
}

static void CheckRecentLaunchOrder(string root, string folder, string file, string exe)
{
    var dbPath = Path.Combine(root, "recent-order.db");
    var store = new ShortcutStore(dbPath);
    var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Closed group", false);
    var a = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Never used", "", folder, null);
    var b = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Recently used", "", folder, group.Id);
    var c = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Older used", "", folder, null);
    var other = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "File", "", file, null);
    var state = LauncherState.Empty.SaveGroup(group).SaveShortcut(a).SaveShortcut(b).SaveShortcut(c).SaveShortcut(other);
    store.Save(state);
    // Simulate a genuine schema 3 database without recency data.
    using (var connection = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "ALTER TABLE shortcuts DROP COLUMN protected_notes; ALTER TABLE shortcuts DROP COLUMN tags; ALTER TABLE shortcuts DROP COLUMN last_launch_utc_ticks; PRAGMA user_version=3;";
        command.ExecuteNonQuery();
    }
    store = new ShortcutStore(dbPath);
    var migrated = store.Load();
    Check(migrated.Shortcuts.OrderBy(x => x.Id).SequenceEqual(state.Shortcuts.OrderBy(x => x.Id)) &&
          migrated.Groups.SequenceEqual(state.Groups), "Schema 4 migration preserves all previous shortcuts and groups");
    var now = DateTime.UtcNow.Ticks;
    store.RecordLaunch(c.Id, now - 10);
    store.RecordLaunch(b.Id, now);
    store.RecordLaunch(other.Id, now + 10);
    var loaded = store.Load();
    Check(loaded.InRecentOrder(ShortcutKind.Folders, "").Select(x => x.Id).SequenceEqual(new[] { b.Id, c.Id, a.Id }),
          "Recent order is newest first across collapsed groups, never-used last, and scoped to the current tab");
    Check(loaded.InRecentOrder(ShortcutKind.Folders, "used").Select(x => x.Id).SequenceEqual(new[] { b.Id, c.Id, a.Id }),
          "Recent order honors the name filter");
    Check(loaded.InRecentOrder(ShortcutKind.Folders, "older").Single().Id == c.Id,
          "Filtering skips nonmatching recent entries");
    Check(loaded.Children(ShortcutKind.Folders, null).Select(x => x.Id)
              .SequenceEqual(state.Children(ShortcutKind.Folders, null).Select(x => x.Id)) &&
          !loaded.Groups.Single().IsExpanded, "Recording launches never changes custom order or group expansion");
    var updated = loaded.SaveShortcut(b with { Name = "Renamed" });
    Check(updated.Shortcuts.Single(x => x.Id == b.Id).LastLaunchUtcTicks == now,
          "Editing a shortcut preserves its launch history");
    store.Save(updated);
    Check(store.Load().Shortcuts.Single(x => x.Id == b.Id).LastLaunchUtcTicks == now,
          "Normal library writes preserve recency");
    var archive = Path.Combine(root, "recent-order.json");
    ShortcutExchange.Export(archive, store.Load(), new LauncherSettings());
    Check(ShortcutExchange.Import(archive).Data.Shortcuts.Single(x => x.Id == b.Id).LastLaunchUtcTicks == now,
          "The existing archive format round-trips optional recency data");
    var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(archive))!;
    foreach (var item in json["Data"]!["Shortcuts"]!.AsArray())
        item!.AsObject().Remove("LastLaunchUtcTicks");
    File.WriteAllText(archive, json.ToJsonString());
    Check(ShortcutExchange.Import(archive).Data.Shortcuts.All(x => x.LastLaunchUtcTicks is null),
          "Older archives without recency remain compatible");
    Throws<ArgumentOutOfRangeException>(() => store.RecordLaunch(b.Id, -1));
    Throws<InvalidOperationException>(() => store.RecordLaunch(Guid.NewGuid(), now));
    store.RecordLaunch(a.Id, now + 20);
    Check(store.Load().InRecentOrder(ShortcutKind.Folders, "").First().Id == a.Id,
          "A subsequent successful launch moves an item to the front");
}

static void CheckWatchedProcesses(string root)
{
    var store = new SettingsStore(Path.Combine(root, "watched-settings.json"));
    Check(store.Load().WatchedProcesses.Length == 0, "Process watch list is empty by default");
    var watch = new WatchedProcess(Path.Combine(root, "example.exe"), "Example", "--profile test");
    store.Save(new LauncherSettings { WatchedProcesses = new[] { watch } });
    Check(store.Load().WatchedProcesses.SequenceEqual(new[] { watch }), "Explicit process watch list persists");
    var archive = Path.Combine(root, "watched-archive.json");
    ShortcutExchange.Export(archive, LauncherState.Empty, store.Load());
    Check(ShortcutExchange.Import(archive).Settings!.WatchedProcesses.SequenceEqual(new[] { watch }),
          "Process watch list survives settings archive export/import");
    Throws<InvalidDataException>(() => store.Save(new LauncherSettings { WatchedProcesses = new[] { watch, watch } }));
    Throws<InvalidDataException>(() => store.Save(new LauncherSettings
    {
        WatchedProcesses = new[] { watch with { ExecutablePath = "relative.exe" } }
    }));
    Check(store.Load().WatchedProcesses.SequenceEqual(new[] { watch }), "Invalid watch lists cannot replace saved settings");
}

static void CheckProtectedNotes(string root)
{
    var db = Path.Combine(root, "notes.db");
    var store = new ShortcutStore(db);
    var entry = new Shortcut(Guid.NewGuid(), ShortcutKind.Websites, "Notes test", "", "https://example.com", null);
    store.Save(LauncherState.Empty.SaveShortcut(entry));
    using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "ALTER TABLE shortcuts DROP COLUMN protected_notes; PRAGMA user_version=5;";
        command.ExecuteNonQuery();
    }
    store = new ShortcutStore(db);
    Check(store.Load().Shortcuts.Single() == entry, "Schema 6 migration preserves old shortcuts without notes");
    var updated = entry with { ProtectedNotes = "dpapi:opaque-test-ciphertext" };
    store.Save(LauncherState.Empty.SaveShortcut(updated));
    Check(store.Load().Shortcuts.Single() == updated, "Protected notes persist with the shortcut");
    var archive = Path.Combine(root, "notes-archive.json");
    ShortcutExchange.Export(archive, store.Load(), new LauncherSettings());
    Check(ShortcutExchange.Import(archive).Data.Shortcuts.Single().ProtectedNotes == updated.ProtectedNotes,
          "Archives preserve the opaque notes payload");
    Check(!store.Load().Filter(ShortcutKind.Websites, "opaque-test-ciphertext").Any(),
          "Private notes do not participate in search");
    Check(LauncherState.Empty.Merge(store.Load()).Shortcuts.Single().ProtectedNotes == updated.ProtectedNotes,
          "Merging keeps protected notes on copied shortcuts");
    store.Save(LauncherState.Empty.SaveShortcut(updated with { ProtectedNotes = null }));
    Check(store.Load().Shortcuts.Single().ProtectedNotes is null, "Clearing protected notes persists");
}

static void CheckTags(string root, string folder, string file)
{
    var dbPath = Path.Combine(root, "tags.db");
    var store = new ShortcutStore(dbPath);
    var group = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "Closed group", false);
    var a = new Shortcut(Guid.NewGuid(), ShortcutKind.Folders, "Development", "Local source", folder, group.Id);
    var b = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "File", "Other tab", file, null);
    var before = LauncherState.Empty.SaveGroup(group).SaveShortcut(a).SaveShortcut(b);
    store.Save(before);
    using (var connection = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "ALTER TABLE shortcuts DROP COLUMN protected_notes; ALTER TABLE shortcuts DROP COLUMN tags; PRAGMA user_version=4;";
        command.ExecuteNonQuery();
    }
    store = new ShortcutStore(dbPath);
    var migrated = store.Load();
    Check(migrated.Shortcuts.OrderBy(x => x.Id).SequenceEqual(before.Shortcuts.OrderBy(x => x.Id)) &&
          migrated.Groups.SequenceEqual(before.Groups), "Schema 5 migration preserves existing records and leaves tags empty");
    const string tags = "SQL, AEP, українська";
    var updated = migrated.SaveShortcut(a with { Tags = tags }).SaveShortcut(b with { Tags = "SQL" });
    store.Save(updated);
    store.RecordLaunch(a.Id, DateTime.UtcNow.Ticks);
    var loaded = new ShortcutStore(dbPath).Load();
    var saved = loaded.Shortcuts.Single(x => x.Id == a.Id);
    Check(saved.Tags == tags && saved.LastLaunchUtcTicks is not null, "Tags and recency persist independently");
    Check(loaded.Filter(ShortcutKind.Folders, "sql").Single().Id == a.Id &&
          loaded.Filter(ShortcutKind.Files, "sql").Single().Id == b.Id, "Tag search is case-insensitive and scoped to the tab");
    Check(loaded.Filter(ShortcutKind.Folders, "  УКРАЇНСЬКА ").Single().Id == a.Id, "Unicode tags and trimmed queries work");
    Check(loaded.Filter(ShortcutKind.Folders, "local source").Single().Id == a.Id &&
          loaded.Filter(ShortcutKind.Folders, "development").Single().Id == a.Id, "Description and name search work alongside tags");
    Check(!loaded.Filter(ShortcutKind.Folders, "not a match").Any() &&
          loaded.Filter(ShortcutKind.Folders, " ").Single().Id == a.Id, "Nonmatches and blank queries behave as before");
    Check(loaded.InRecentOrder(ShortcutKind.Folders, "aep").Single().Id == a.Id &&
          !loaded.Groups.Single().IsExpanded, "Recent mode uses tag search without changing group state");
    var archive = Path.Combine(root, "tags.json");
    ShortcutExchange.Export(archive, loaded, new LauncherSettings { HideOnAltTab = true });
    var restored = ShortcutExchange.Import(archive);
    Check(restored.Data.Shortcuts.Single(x => x.Id == a.Id).Tags == tags && restored.Settings?.HideOnAltTab == true,
          "Tags and Alt+Tab preference round-trip through JSON");
    Check(LauncherState.Empty.Merge(restored.Data).Shortcuts.Any(x => x.Tags == tags && x.Id != a.Id),
          "Merge imports tags and assigns new identities");
    var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(archive))!;
    foreach (var item in json["Data"]!["Shortcuts"]!.AsArray())
        item!.AsObject().Remove("Tags");
    json["Settings"]!.AsObject().Remove("HideOnAltTab");
    File.WriteAllText(archive, json.ToJsonString());
    var legacy = ShortcutExchange.Import(archive);
    Check(legacy.Data.Shortcuts.All(x => x.Tags is null) && legacy.Settings?.HideOnAltTab == false,
          "Older JSON without new optional fields stays compatible");
    store.Save(loaded.SaveShortcut(saved with { Tags = null }));
    Check(store.Load().Shortcuts.Single(x => x.Id == a.Id).Tags is null &&
          !store.Load().Filter(ShortcutKind.Folders, "aep").Any(), "Clearing tags removes them from search");
}

static void CheckSettingsArchive(string root, string exe)
{
    var archivePath = Path.Combine(root, "full-backup.json");
    var settings = new LauncherSettings
    {
        Theme = LauncherTheme.Light,
        ZoomPercent = 140,
        BackgroundTransparencyPercent = 100,
        AllowBackgroundClickThrough = true,
        StartWithWindows = false,
        EnableModifierHotkey = false,
        HideOnAltTab = true,
        Hotkey = new HotkeySettings { Key = "F12", Ctrl = false, Alt = true, Shift = true, Win = true }
    };
    var variable = "BADWOLF_ARCHIVE_TEST_" + Guid.NewGuid().ToString("N");
    Environment.SetEnvironmentVariable(variable, root);
    try
    {
        var portable = "%" + variable + "%" + Path.DirectorySeparatorChar + Path.GetFileName(exe);
        settings.ProgramPaths[LaunchMode.Firefox] = exe;
        settings.ProgramPaths[LaunchMode.NotepadPlusPlus] = portable;
        settings.ProgramPaths[LaunchMode.VisualStudio] = Path.Combine(root, "missing.exe");
        settings.ProgramPaths[LaunchMode.GitExtensions] = "relative.exe";
        settings.ProgramPaths[LaunchMode.TotalCommander] = "";
        settings.ProgramPaths[LaunchMode.Explorer] = exe;
        ShortcutExchange.Export(archivePath, LauncherState.Empty, settings);

        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(archivePath))!;
        Check(json["Version"]!.GetValue<int>() == 3 && json["Settings"] is not null,
              "Version 3 export includes application settings");
        var raw = json["Settings"]!["ProgramPaths"]!;
        Check(raw["VisualStudio"]!.GetValue<string>() == settings.ProgramPaths[LaunchMode.VisualStudio],
              "Export preserves the original configured paths without filtering");

        var imported = ShortcutExchange.Import(archivePath);
        var restored = imported.Settings ?? throw new InvalidOperationException("Missing imported settings");
        Check(imported.Version == 3 && restored.Theme == settings.Theme &&
              restored.ZoomPercent == settings.ZoomPercent && restored.StartWithWindows == settings.StartWithWindows &&
              restored.BackgroundTransparencyPercent == settings.BackgroundTransparencyPercent &&
              restored.AllowBackgroundClickThrough == settings.AllowBackgroundClickThrough &&
              restored.EnableModifierHotkey == settings.EnableModifierHotkey && restored.Hotkey == settings.Hotkey &&
              restored.HideOnAltTab == settings.HideOnAltTab,
              "All general settings and hotkey modifiers round-trip");
        Check(restored.ProgramPaths.Count == 2 &&
              restored.ProgramPaths[LaunchMode.Firefox] == exe &&
              restored.ProgramPaths[LaunchMode.NotepadPlusPlus] == portable,
              "Import retains existing executable paths and portable environment variables only");
        Check(settings.ProgramPaths.Count == 6, "Import does not mutate the exported settings");

        foreach (var version in new[] { 1, 2 })
        {
            var legacy = json.DeepClone();
            legacy["Version"] = version;
            legacy.AsObject().Remove("Settings");
            File.WriteAllText(archivePath, legacy.ToJsonString());
            Check(ShortcutExchange.Import(archivePath).Settings is null,
                  $"Version {version} archive leaves settings unchanged");
        }

        var oldArchive = json.DeepClone();
        oldArchive["Settings"]!.AsObject().Remove("BackgroundTransparencyPercent");
        oldArchive["Settings"]!.AsObject().Remove("AllowBackgroundClickThrough");
        File.WriteAllText(archivePath, oldArchive.ToJsonString());
        var oldSettings = ShortcutExchange.Import(archivePath).Settings!;
        Check(oldSettings.BackgroundTransparencyPercent == 0 && !oldSettings.AllowBackgroundClickThrough,
              "Older version 3 archives default to an opaque background without click-through");
        foreach (var transparency in new[] { -1, 101 })
        {
            var invalidTransparency = json.DeepClone();
            invalidTransparency["Settings"]!["BackgroundTransparencyPercent"] = transparency;
            File.WriteAllText(archivePath, invalidTransparency.ToJsonString());
            Throws<InvalidDataException>(() => ShortcutExchange.Import(archivePath));
        }

        var invalid = json.DeepClone();
        invalid["Settings"]!["ZoomPercent"] = 999;
        File.WriteAllText(archivePath, invalid.ToJsonString());
        Throws<InvalidDataException>(() => ShortcutExchange.Import(archivePath));
        invalid = json.DeepClone();
        invalid["Settings"] = null;
        File.WriteAllText(archivePath, invalid.ToJsonString());
        Throws<InvalidDataException>(() => ShortcutExchange.Import(archivePath));
        invalid = json.DeepClone();
        invalid["Version"] = 4;
        File.WriteAllText(archivePath, invalid.ToJsonString());
        Throws<InvalidDataException>(() => ShortcutExchange.Import(archivePath));

        // A path that exists but does not name an executable must be cleared.
        var notExe = Path.Combine(root, "not-an-executable.txt");
        File.WriteAllText(notExe, "");
        settings.ProgramPaths[LaunchMode.TotalCommander] = notExe;
        ShortcutExchange.Export(archivePath, LauncherState.Empty, settings);
        Check(!ShortcutExchange.Import(archivePath).Settings!.ProgramPaths.ContainsKey(LaunchMode.TotalCommander),
              "An existing non-executable file does not populate external application settings");
    }
    finally { Environment.SetEnvironmentVariable(variable, null); }
}

static void CheckApplicationArguments(string root, string exe, string file)
{
    const string arguments = "--profile \"Work profile\" --mode test";
    var app = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Example", "", exe, null);
    var fileEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "File", "", file, null);
    var original = LauncherState.Empty.SaveShortcut(app).SaveShortcut(fileEntry);
    var dbPath = Path.Combine(root, "arguments.db");
    var store = new ShortcutStore(dbPath);
    store.Save(original);
    using (var connection = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "ALTER TABLE shortcuts DROP COLUMN protected_notes; ALTER TABLE shortcuts DROP COLUMN tags; ALTER TABLE shortcuts DROP COLUMN last_launch_utc_ticks; ALTER TABLE shortcuts DROP COLUMN launch_arguments; PRAGMA user_version=2;";
        command.ExecuteNonQuery();
    }
    store = new ShortcutStore(dbPath);
    var migrated = store.Load();
    Check(migrated.Shortcuts.OrderBy(x => x.Id).SequenceEqual(original.Shortcuts.OrderBy(x => x.Id)),
          "Version 2 database migration retains entries with no custom arguments");
    var updatedApp = app with { LaunchArguments = arguments };
    store.Save(migrated.SaveShortcut(updatedApp));
    var saved = store.Load();
    Check(saved.Shortcuts.Single(x => x.Id == app.Id).LaunchArguments == arguments, "Application arguments persist verbatim in SQLite");

    var planner = new LaunchPlanner(new FakeResolver());
    foreach (var elevated in new[] { false, true })
    {
        var plan = planner.Create(updatedApp, elevated);
        Check(plan.FileName == exe && plan.Elevated == elevated && plan.RawArguments == arguments &&
              plan.Arguments.Count == 0 && plan.WorkingDirectory == Path.GetDirectoryName(exe),
              $"Application arguments retain quoting and original target (elevated={elevated})");
    }
    Check(planner.Create(app, false).RawArguments is null, "Old application shortcut has no custom arguments");
    var link = updatedApp with { Target = Path.Combine(root, "Example.lnk") };
    Throws<ArgumentException>(() => planner.Create(link, false));
    Throws<ArgumentException>(() => planner.Create(updatedApp with { LaunchArguments = "invalid\0argument" }, false));
    Throws<InvalidOperationException>(() => store.Save(saved.SaveShortcut(fileEntry with { LaunchArguments = arguments })));
    Throws<InvalidOperationException>(() => store.Save(saved.SaveShortcut(link)));
    Check(store.Load().Shortcuts.Single(x => x.Id == app.Id).LaunchArguments == arguments,
          "Invalid arguments do not change saved shortcuts");

    var archivePath = Path.Combine(root, "arguments.json");
    ShortcutExchange.Export(archivePath, saved, new LauncherSettings());
    var imported = ShortcutExchange.Import(archivePath).Data;
    Check(imported.Shortcuts.Single(x => x.Id == app.Id).LaunchArguments == arguments,
          "JSON archive preserves quoted application arguments");
    Check(saved.Merge(imported).Shortcuts.Count(x => x.LaunchArguments == arguments) == 2,
          "Merge preserves original and copied application arguments");
    var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(archivePath))!;
    legacy["Version"] = 1;
    legacy.AsObject().Remove("Settings");
    foreach (var item in legacy["Data"]!["Shortcuts"]!.AsArray())
        item!.AsObject().Remove("LaunchArguments");
    File.WriteAllText(archivePath, legacy.ToJsonString());
    Check(ShortcutExchange.Import(archivePath).Data.Shortcuts.All(x => x.LaunchArguments is null),
          "Version 1 archive imports with empty application arguments");
}

static void CheckLaunchPreferences(string root, string folder, string file, string exe)
{
    var kind = ShortcutKind.Folders;
    var group = new ShortcutGroup(Guid.NewGuid(), kind, "Parent");
    var nested = new ShortcutGroup(Guid.NewGuid(), kind, "Child", false, group.Id);
    var a = new Shortcut(Guid.NewGuid(), kind, "Project", "Description", folder, nested.Id);
    var b = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "Source", "", file, null);
    var app = new Shortcut(Guid.NewGuid(), ShortcutKind.Applications, "Program", "", exe, null);
    var original = LauncherState.Empty.SaveGroup(group).SaveGroup(nested).SaveShortcut(a).SaveShortcut(b).SaveShortcut(app);
    Check(a.EffectiveMode == LaunchMode.Explorer && b.EffectiveMode == LaunchMode.Default, "Historic links use Explorer and Default");
    var dbPath = Path.Combine(root, "preferences.db");
    var store = new ShortcutStore(dbPath);
    store.Save(original);

    // Reconstruct the preceding (v1) database schema in an isolated file.
    // The test never changes the user's real database.
    using (var connection = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "ALTER TABLE shortcuts DROP COLUMN protected_notes; ALTER TABLE shortcuts DROP COLUMN tags; ALTER TABLE shortcuts DROP COLUMN last_launch_utc_ticks; ALTER TABLE shortcuts DROP COLUMN launch_arguments; ALTER TABLE shortcuts DROP COLUMN preferred_mode; PRAGMA user_version=1;";
        command.ExecuteNonQuery();
    }
    store = new ShortcutStore(dbPath);
    var migrated = store.Load();
    Check(migrated.Groups.OrderBy(x => x.Id).SequenceEqual(original.Groups.OrderBy(x => x.Id)) &&
          migrated.Shortcuts.OrderBy(x => x.Id).SequenceEqual(original.Shortcuts.OrderBy(x => x.Id)),
          "Version 1 database migration preserves hierarchy, order and metadata");
    var updated = migrated.SaveShortcut(a with { PreferredMode = LaunchMode.TotalCommander })
        .SaveShortcut(b with { PreferredMode = LaunchMode.NotepadPlusPlus });
    store.Save(updated);
    var loaded = new ShortcutStore(dbPath).Load();
    var folderEntry = loaded.Shortcuts.Single(s => s.Id == a.Id);
    var fileEntry = loaded.Shortcuts.Single(s => s.Id == b.Id);
    Check(folderEntry.PreferredMode == LaunchMode.TotalCommander &&
          fileEntry.PreferredMode == LaunchMode.NotepadPlusPlus, "Preferred applications persist in SQLite");
    Check(loaded.Find(a.Id).SortOrder == original.Find(a.Id).SortOrder &&
          loaded.Find(a.Id).ParentId == nested.Id, "Editing mode preserves position and parent");
    Throws<InvalidOperationException>(() => store.Save(loaded.SaveShortcut(folderEntry with { PreferredMode = LaunchMode.Firefox })));
    Throws<InvalidOperationException>(() => store.Save(loaded.SaveShortcut(fileEntry with { PreferredMode = LaunchMode.Cmd })));
    Throws<InvalidOperationException>(() => store.Save(loaded.SaveShortcut(app with { PreferredMode = LaunchMode.VisualStudio })));
    Check(store.Load().Shortcuts.Single(s => s.Id == a.Id).PreferredMode == LaunchMode.TotalCommander, "Invalid mode does not modify database");
    var planner = new LaunchPlanner(new FakeResolver());
    Check(planner.Create(folderEntry, false).FileName == LaunchMode.TotalCommander.ToString(), "Folder preferred launch plan");
    Check(planner.Create(fileEntry, true).FileName == LaunchMode.NotepadPlusPlus.ToString() &&
          planner.Create(fileEntry, true).Elevated, "File preferred elevated launch plan");
    Check(planner.Create(folderEntry, LaunchMode.Explorer, false).FileName == LaunchMode.Explorer.ToString(),
          "Explicit toolbar override takes precedence for one launch");

    var copy = folderEntry with { Id = Guid.NewGuid(), Name = "Project copy" };
    var copied = loaded.SaveShortcut(copy);
    Check(copied.Shortcuts.Single(s => s.Id == copy.Id).PreferredMode == folderEntry.PreferredMode, "Copy retains launch preference");
    var moved = copied.Move(copy.Id, group.Id);
    Check(moved.Shortcuts.Single(s => s.Id == copy.Id).PreferredMode == folderEntry.PreferredMode, "Moving retains launch preference");

    var archivePath = Path.Combine(root, "preferences.json");
    ShortcutExchange.Export(archivePath, loaded, new LauncherSettings());
    var imported = ShortcutExchange.Import(archivePath).Data;
    Check(imported.Shortcuts.Single(s => s.Id == a.Id).PreferredMode == LaunchMode.TotalCommander &&
          imported.Shortcuts.Single(s => s.Id == b.Id).PreferredMode == LaunchMode.NotepadPlusPlus,
          "JSON archive round-trips preferred applications");
    Check(loaded.Merge(imported).Shortcuts.Count(s => s.PreferredMode == LaunchMode.NotepadPlusPlus) == 2,
          "Import merge retains preferred applications");
    var legacyJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(archivePath))!;
    foreach (var item in legacyJson["Data"]!["Shortcuts"]!.AsArray())
        item!.AsObject().Remove("PreferredMode");
    File.WriteAllText(archivePath, legacyJson.ToJsonString());
    var legacyArchive = ShortcutExchange.Import(archivePath).Data;
    Check(legacyArchive.Shortcuts.Single(s => s.Id == a.Id).EffectiveMode == LaunchMode.Explorer &&
          legacyArchive.Shortcuts.Single(s => s.Id == b.Id).EffectiveMode == LaunchMode.Default,
          "Older JSON archives without preferred modes remain compatible");

    var linkPath = Path.Combine(root, "Example shortcut.lnk");
    // Only the launch plan is tested here; this is not executed as a Windows link.
    File.WriteAllText(linkPath, "");
    var link = app with { Target = linkPath };
    var normalLink = planner.Create(link, false);
    var elevatedLink = planner.Create(link, true);
    Check(normalLink.FileName == linkPath && normalLink.WorkingDirectory is null && !normalLink.Elevated,
          "Shell shortcut launch preserves the original link and its working directory");
    Check(elevatedLink.FileName == linkPath && elevatedLink.WorkingDirectory is null && elevatedLink.Elevated,
          "Shell shortcut elevation uses the same explicit link");
    Throws<ArgumentException>(() => LaunchPlanner.ValidateTarget(ShortcutKind.Applications, file));
}

static void CheckHierarchy(string root, string folder, string file)
{
    var kind = ShortcutKind.Folders;
    var a = new ShortcutGroup(Guid.NewGuid(), kind, "A");
    var b = new ShortcutGroup(Guid.NewGuid(), kind, "B", ParentId: a.Id);
    var c = new ShortcutGroup(Guid.NewGuid(), kind, "C");
    var d = new ShortcutGroup(Guid.NewGuid(), kind, "D", ParentId: b.Id, IsExpanded: false);
    var x = new Shortcut(Guid.NewGuid(), kind, "Z shortcut", "Description", folder, a.Id);
    var y = new Shortcut(Guid.NewGuid(), kind, "A shortcut", "", folder, b.Id);
    var z = new Shortcut(Guid.NewGuid(), kind, "Root shortcut", "", folder, null);
    var fileEntry = new Shortcut(Guid.NewGuid(), ShortcutKind.Files, "File", "", file, null);
    var tree = LauncherState.Empty.SaveGroup(a).SaveGroup(b).SaveGroup(c).SaveGroup(d)
        .SaveShortcut(x).SaveShortcut(y).SaveShortcut(z).SaveShortcut(fileEntry);
    tree.Validate();
    Check(tree.Children(kind, null).Select(n => n.Id).SequenceEqual(new[] { a.Id, c.Id, z.Id }), "Mixed root group and shortcut order");
    Check(tree.Children(kind, a.Id).Select(n => n.Id).SequenceEqual(new[] { b.Id, x.Id }), "Mixed child group and shortcut order");
    Check(tree.GroupPath(d.Id) == "A / B / D", "Nested group path");
    var db = new ShortcutStore(Path.Combine(root, "hierarchy.db"));
    db.Save(tree);
    var loaded = new ShortcutStore(Path.Combine(root, "hierarchy.db")).Load();
    Check(loaded.Groups.Single(g => g.Id == d.Id).ParentId == b.Id &&
          !loaded.Groups.Single(g => g.Id == d.Id).IsExpanded, "Nested parent and collapsed state persist");
    Check(loaded.Children(kind, null).Select(n => n.Id).SequenceEqual(tree.Children(kind, null).Select(n => n.Id)), "Mixed order persists");
    var renamed = loaded.SaveShortcut(x with { Name = "Renamed", Description = "Edited" });
    Check(renamed.Find(x.Id).SortOrder == loaded.Find(x.Id).SortOrder, "Editing a shortcut does not reorder it");
    var renamedGroup = loaded.SaveGroup(b with { Name = "Renamed group" });
    Check(renamedGroup.Find(b.Id).SortOrder == loaded.Find(b.Id).SortOrder, "Renaming a group does not reorder it");
    var reordered = loaded.MoveRelative(z.Id, -1);
    Check(reordered.Children(kind, null).Select(n => n.Id).SequenceEqual(new[] { a.Id, z.Id, c.Id }), "Move up across a sibling group");
    reordered = reordered.MoveRelative(z.Id, 1);
    Check(reordered.Children(kind, null).Select(n => n.Id).SequenceEqual(new[] { a.Id, c.Id, z.Id }), "Move down across a sibling group");
    var moved = loaded.Drop(x.Id, b.Id, DropPlacement.Inside);
    Check(moved.Find(x.Id).ParentId == b.Id && moved.Children(kind, b.Id).Last().Id == x.Id, "Drop shortcut inside group");
    moved = moved.Drop(x.Id, y.Id, DropPlacement.Before);
    Check(moved.Children(kind, b.Id).Select(n => n.Id).SequenceEqual(new[] { d.Id, x.Id, y.Id }), "Drop before sibling");
    moved = moved.Drop(d.Id, y.Id, DropPlacement.After);
    Check(moved.Children(kind, b.Id).Select(n => n.Id).SequenceEqual(new[] { x.Id, y.Id, d.Id }), "Drop group after shortcut");
    moved = moved.Drop(b.Id, c.Id, DropPlacement.Inside);
    Check(moved.GroupPath(d.Id) == "C / B / D" && moved.Find(x.Id).ParentId == b.Id, "Moving a group preserves its entire subtree");
    moved = moved.Drop(b.Id, null, DropPlacement.Root);
    Check(moved.Find(b.Id).ParentId is null && moved.GroupPath(d.Id) == "B / D", "Drop group at root");
    moved = moved.Drop(x.Id, null, DropPlacement.Root);
    Check(moved.Find(x.Id).ParentId is null, "Drop shortcut at root");
    Throws<InvalidOperationException>(() => moved.Drop(b.Id, d.Id, DropPlacement.Inside));
    Throws<InvalidOperationException>(() => moved.Drop(b.Id, d.Id, DropPlacement.Before));
    Throws<InvalidOperationException>(() => moved.Drop(b.Id, b.Id, DropPlacement.Inside));
    Throws<InvalidOperationException>(() => moved.Drop(b.Id, fileEntry.Id, DropPlacement.Before));
    Throws<InvalidOperationException>(() => moved.Drop(b.Id, x.Id, DropPlacement.Inside));
    Throws<InvalidOperationException>(() => moved.Move(fileEntry.Id, a.Id));
    Throws<InvalidOperationException>(() => (moved with { Groups = moved.Groups.Select(g =>
        g.Id == b.Id ? g with { ParentId = d.Id } : g).ToArray() }).Validate());
    Check(moved.Find(b.Id).ParentId is null, "Rejected moves leave the original state unchanged");
    db.Save(moved);
    Check(db.Load().GroupPath(d.Id) == "B / D" && db.Load().Find(x.Id).ParentId is null, "Moves persist in SQLite");
    var promoted = loaded.RemoveGroup(b.Id);
    Check(promoted.Find(d.Id).ParentId == a.Id && promoted.Find(y.Id).ParentId == a.Id &&
          promoted.Children(kind, a.Id).Select(n => n.Id).SequenceEqual(new[] { d.Id, y.Id, x.Id }), "Delete group promotes its children in place");
    db.Save(promoted);
    Check(db.Load().Shortcuts.Count == loaded.Shortcuts.Count && db.Load().Groups.Count == loaded.Groups.Count - 1, "Group deletion keeps descendants in database");
    var copy = x with { Id = Guid.NewGuid(), Name = "Copy" };
    var copied = loaded.SaveShortcut(copy);
    Check(copied.Shortcuts.Count == loaded.Shortcuts.Count + 1 &&
          copied.Shortcuts.Single(s => s.Id == copy.Id).Target == x.Target &&
          copied.Shortcuts.Single(s => s.Id == x.Id).Name == x.Name, "Copy uses a new ID and preserves original");
    Check(copied.Children(kind, a.Id).Last().Id == copy.Id, "Copy is appended to its group");

    var archive = Path.Combine(root, "library.json");
    ShortcutExchange.Export(archive, loaded, new LauncherSettings());
    var imported = ShortcutExchange.Import(archive).Data;
    Check(imported.Groups.OrderBy(g => g.Id).SequenceEqual(loaded.Groups.OrderBy(g => g.Id)) &&
          imported.Shortcuts.OrderBy(s => s.Id).SequenceEqual(loaded.Shortcuts.OrderBy(s => s.Id)), "JSON archive round-trips all records");
    var merged = loaded.Merge(imported);
    Check(merged.Groups.Count == loaded.Groups.Count * 2 && merged.Shortcuts.Count == loaded.Shortcuts.Count * 2, "Merge retains original and adds copies");
    var importedIds = merged.Groups.Where(g => !loaded.Groups.Any(old => old.Id == g.Id)).Select(g => g.Id).ToHashSet();
    Check(merged.Groups.Where(g => importedIds.Contains(g.Id)).All(g => g.ParentId is null || importedIds.Contains(g.ParentId.Value)), "Merge remaps nested group IDs");
    Check(merged.Shortcuts.Where(s => !loaded.Shortcuts.Any(old => old.Id == s.Id))
        .All(s => s.GroupId is null || importedIds.Contains(s.GroupId.Value)), "Merge remaps shortcut parent IDs");
    db.Save(merged);
    Check(db.Load().Groups.Count == merged.Groups.Count, "Merged library persists");
    var invalid = Path.Combine(root, "invalid.json");
    File.WriteAllText(invalid, "{\"Version\":3,\"Data\":{\"Groups\":[],\"Shortcuts\":[]}}");
    Throws<InvalidDataException>(() => ShortcutExchange.Import(invalid));
    File.WriteAllText(invalid, "{\"Version\":1,\"Data\":{\"Groups\":null,\"Shortcuts\":[]}}");
    Throws<InvalidOperationException>(() => ShortcutExchange.Import(invalid));
    Check(db.Load().Groups.Count == merged.Groups.Count, "Invalid archive does not modify existing library");

    var deep = LauncherState.Empty;
    Guid? parent = null;
    for (var i = 0; i < LauncherState.MaxGroupDepth; i++)
    {
        var g = new ShortcutGroup(Guid.NewGuid(), kind, "Level " + i, ParentId: parent);
        deep = deep.SaveGroup(g);
        parent = g.Id;
    }
    deep.Validate();
    Throws<InvalidOperationException>(() => deep.SaveGroup(new(Guid.NewGuid(), kind, "Too deep", ParentId: parent)).Validate());
}

static void CheckLegacyMigration(string root, string folder)
{
    var path = Path.Combine(root, "legacy.db");
    var groupId = Guid.NewGuid();
    var rootFirst = Guid.NewGuid();
    var rootLast = Guid.NewGuid();
    var childId = Guid.NewGuid();
    using (var connection = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE shortcut_groups (
              id TEXT PRIMARY KEY NOT NULL, kind INTEGER NOT NULL, name TEXT NOT NULL,
              expanded INTEGER NOT NULL, UNIQUE (id,kind)
            );
            CREATE TABLE shortcuts (
              id TEXT PRIMARY KEY NOT NULL, kind INTEGER NOT NULL, name TEXT NOT NULL,
              description TEXT NOT NULL, target TEXT NOT NULL, group_id TEXT NULL,
              FOREIGN KEY (group_id,kind) REFERENCES shortcut_groups(id,kind)
            );
            INSERT INTO shortcut_groups VALUES ($group,0,'Old group',0);
            INSERT INTO shortcuts VALUES ($last,0,'Z root','Existing description',$folder,NULL);
            INSERT INTO shortcuts VALUES ($first,0,'A root','',$folder,NULL);
            INSERT INTO shortcuts VALUES ($child,0,'Child','Child description',$folder,$group);
            """;
        command.Parameters.AddWithValue("$group", groupId.ToString());
        command.Parameters.AddWithValue("$last", rootLast.ToString());
        command.Parameters.AddWithValue("$first", rootFirst.ToString());
        command.Parameters.AddWithValue("$child", childId.ToString());
        command.Parameters.AddWithValue("$folder", folder);
        command.ExecuteNonQuery();
    }
    var store = new ShortcutStore(path);
    var migrated = store.Load();
    Check(migrated.Groups.Count == 1 && migrated.Shortcuts.Count == 3, "Legacy database migration retains all records");
    Check(migrated.Children(ShortcutKind.Folders, null).Select(x => x.Id).SequenceEqual(new[] { rootFirst, rootLast, groupId }), "Legacy display order is preserved");
    Check(migrated.Groups.Single().Id == groupId && !migrated.Groups.Single().IsExpanded &&
          migrated.Groups.Single().ParentId is null, "Legacy group metadata preserved");
    Check(migrated.Shortcuts.Single(x => x.Id == childId).GroupId == groupId &&
          migrated.Shortcuts.Single(x => x.Id == childId).Description == "Child description" &&
          migrated.Shortcuts.Single(x => x.Id == rootLast).Target == folder, "Legacy shortcut metadata preserved");
    var nested = new ShortcutGroup(Guid.NewGuid(), ShortcutKind.Folders, "New nested group", ParentId: groupId);
    store.Save(migrated.SaveGroup(nested).Move(childId, nested.Id));
    Check(new ShortcutStore(path).Load().Find(childId).ParentId == nested.Id, "Migrated database supports nested groups and reopening");
}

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

