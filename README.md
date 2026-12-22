# BadWolfLauncher

BadWolfLauncher is a customizable Windows desktop launcher that provides quick access to frequently used folders, files, websites, and applications from a single full-screen interface.

It is designed to run in the background in the Windows system tray and to be accessible at any time using a configurable global keyboard shortcut.

> **Project status:** v0.8.0 release candidate. Previous releases are available on [GitHub Releases](https://github.com/badwolf-vitalii/BadWolfLauncher/releases). This update adds Daily notes, a sixth tab for dated notes, optional Jira-style durations, a custom calendar and a searchable archive.

## Daily notes

Open **Daily notes** with Ctrl+6. The current local date opens by default and advances at midnight when you are viewing today. Use the previous/next day buttons, the date button to open the custom calendar, or **Today**. The calendar marks dates with notes; **Only dates with notes** hides empty days and skips empty months. This filter is off by default.

Each day has multiline notes with an optional Jira-style duration (`15m`, `4h`, `2h 30m`, `3d`, `1w`). Invalid durations are highlighted without discarding entered text. Use the accent **+** button or Ctrl+Plus (including the numeric keypad) to add another note when no blank draft exists. Delete requires confirmation unless the note is an untouched blank draft. Edits save automatically to a separate local JSON file; unlike private shortcut notes, daily notes are not encrypted.

The toolbar uses theme-aware vector icons for date navigation, the calendar, archive and Today, with tooltips. The multiline editor retains the native WPF caret at reduced zoom, including on empty lines. **Archive** (F3) shows dates with non-empty notes, newest first, with text/duration search, month and duration filters and ten dates per page. Select a date to open its notes. Empty drafts are not stored or shown in the calendar/archive.

## General behavior

- Enable startup with Windows by default, with an option to disable or re-enable it in Settings. Launch directly into the system tray without showing the main window.
- Open the main window in full-screen mode using the system tray icon, the configurable global keyboard shortcut, or Ctrl+Alt+Win (enabled by default).
- Press `Esc` in the main window to hide it and return to the system tray without terminating the application.
- Hide the main window after Windows accepts a launch request; keep it visible when a launch fails or an elevation request is cancelled.
- Open full-screen on the monitor containing the mouse pointer. Only one launcher instance runs per Windows session.
- Provide an explicit Exit command in the tray menu to terminate the application.
- Provide a settings interface for changing the global shortcut and configuring paths to supported external programs when needed.
- Keep the launcher running with normal user privileges. Request elevation only for individual launch operations that require it.

## Main window

Press either Windows key alone while the main launcher window is in the foreground to switch all four shortcut-library tabs between their custom grouped order and a flat **Recent** order. The most recently accepted launch is first; never-launched shortcuts follow in their original full-tree order. Recent order includes shortcuts from collapsed groups, respects the current filter and does not change saved group membership, expansion or manual order. The **Order: Custom / Order: Recent** button also switches modes; the view mode remains selected across tabs and hide/show during the current session. Reordering and drag-and-drop are disabled in Recent order. The Processes tab has its own watch list and does not participate in Recent order.

The launcher consumes the matching Windows-key down/up pair for a solo tap begun in the foreground main window, preventing Start from opening. The hook passes unrelated keys through when other windows (including modal dialogs) are foreground, while still completing any key pairs already captured by the launcher. Ctrl/Alt/Shift-first chords retain their normal Windows behavior. A Windows-key-first chord in the launcher cancels the toggle and is reserved while the launcher is foreground; its additional key pairs are consumed to prevent unintended typing or launching a shortcut. The configured global hotkey takes precedence over solo Win, including Win+grave/tilde and other combinations containing Win. Those combinations are also recognized by the shared hook, with native RegisterHotKey retained for registration/conflict checking and duplicate WM_HOTKEY notifications coalesced. Other configured combinations keep their ordinary native delivery. The production hook never injects keys or records typed input. It runs on a dedicated message-loop thread instead of the WPF dispatcher to avoid silent removal during UI stalls, refreshes on activation, and accepts Windows-key events from remappers, remote desktops and accessibility tools. If Windows refuses registration, the order button's tooltip reports the error and activation retries the hook. Use the order button as a fallback. Successful shortcut launches (including a document opened through the application's Recent Files dialog) update only that shortcut's last launch timestamp. Cancelled or rejected launch requests do not change history. Windows accepting a launch request is not a guarantee that the target application completed startup.

If Start still opens while the launcher is active, or a browser does not receive keyboard focus after a website launch, reproduce the problem and inspect `%LOCALAPPDATA%\BadWolfLauncher\windows-key-diagnostics.log`. The current session log contains the build identifier, hook registration, main/foreground window handles, activation changes, left/right Win events, modifier state, suppression decisions, and order changes. Solo Win, configured Win-modified hotkeys, and Ctrl+Alt+Win share a single low-level keyboard hook. Keyboard Raw Input is not registered, avoiding a Windows hook delivery conflict when the launcher itself is foreground. Website handoffs also log the associated executable's basename, candidate count, browser PID/window handle, foreground-permission and activation results, and visibility/foreground state before and after the Shell request, without storing the URL or full executable path. Native keyboard focus (GUI thread active/focused HWND, focus root, process basename, window class and menu/capture state) is sampled before and after handoff and passively for up to eight seconds after each accepted website launch. The observation records changes and periodic checkpoints and stops on reopen/exit. For Firefox only, a single, narrowly scoped recovery is permitted during the first three seconds if a uniquely identified visible browser window loses foreground to its own hidden remoting window for at least 200 ms. The candidate must still match the exact executable, original window and process, and the remoting window must be hidden and on the same GUI thread. Unrelated foreground changes, ambiguous targets or an expired observation cancel recovery; a rejected activation is never retried. Firefox remoting class names are redacted to omit the embedded profile path; other path-bearing class names are also redacted. No ordinary key identities, typed text, shortcut targets, full executable paths or other window titles are logged. The log is written asynchronously, reset at startup, and limited to 256 KiB plus one rotated file. It is local and is not uploaded automatically.

The header displays the application version from the assembly's informational version (without build metadata). The executable, window, system tray and header use the same wolf icon; the multi-resolution ICO and editable SVG source are in `src/BadWolfLauncher/Assets`.

The main window contains six tabs: four shortcut-library tabs, Processes, and Daily notes. Each tab is accessible by clicking its header, pressing the corresponding Ctrl+number shortcut, or cycling through the tabs with Ctrl+Tab and Ctrl+Shift+Tab.

| Key | Tab | Purpose |
| --- | --- | --- |
| `Ctrl+1` | Folders | Open frequently used directories. |
| `Ctrl+2` | Files | Open frequently used files. |
| `Ctrl+3` | Websites | Open saved website URLs. |
| `Ctrl+4` | Applications | Launch installed or portable applications. |
| `Ctrl+5` | Processes | Monitor, close and restart explicitly watched processes. |
| `Ctrl+6` | Daily notes | Keep dated notes and optional Jira-style durations. |

Ctrl+1 through Ctrl+6 switch tabs even when a filter has focus. Ctrl+Tab selects the next tab and Ctrl+Shift+Tab selects the previous tab, wrapping between Daily notes and Folders in either direction. Both cyclic shortcuts preserve the shortcut-library query and return focus to the active tab's input (the note editor on Daily notes), just like Ctrl+1–6. Plain Tab and Shift+Tab keep their ordinary focus-navigation behavior; Alt+Tab remains Windows task switching. Alt+1 through Alt+5 select the corresponding Open with radio button on Folders (Explorer, Total Commander, CMD, PowerShell, Git Extensions); Alt+1 through Alt+4 select Default, Notepad++, Firefox and Visual Studio on Files. The shortcut is a temporary toolbar override, not a change to the stored shortcut preference. It also applies when the filter has focus and no shortcut is explicitly selected: Open with reflects the first visible shortcut's saved mode, and Enter/Shift+Enter use the chosen toolbar mode for that shortcut. Selecting a different shortcut or refreshing the search resets the toolbar to the applicable shortcut's saved mode. Switching order retains the override if the same keyboard target remains. It does nothing for unavailable modes or other tabs. Unmodified number keys remain available for normal typing. Press F2 to edit the selected shortcut (name, description, tags, private notes, target, and group) or group (name and parent). F2 does nothing when no item is selected. Press F3 to focus the filter and select its current text without clearing it. Opening the launcher from its hidden state automatically clears the shortcut-library filter and focuses the active tab's filter. Switching library tabs focuses the shared filter without clearing its text; the query applies to the newly selected library tab. Changing or clearing the query on a library tab changes it for the other library tabs. Processes has an independent filter. Daily notes focuses the current day’s note editor; F3 opens its archive. With the filter focused, press Down to select and focus the first visible shortcut, skipping group headers. Use unmodified Left/Right to move within a visual row and Up/Down to move to the closest card in the neighboring row. With a group header focused, Left collapses it and Right expands it, keeping the header focused and persisting the expansion state. During filtering, matching descendants remain visible and group expansion is not changed. Navigation follows the adaptive grid and automatically scrolls the focused card into view. It skips collapsed descendants and filtered-out shortcuts, stops at grid boundaries, and leaves focus in the filter when no shortcuts are visible. F3 returns to the filter without clearing it.

| Keyboard shortcut | Library action |
| --- | --- |
| Enter | Open the selected shortcut, or the first visible shortcut when the filter has focus and no shortcut is selected, normally (same as double left click) |
| Shift+Enter | Open the selected shortcut, or the first visible shortcut when the filter has focus and no shortcut is selected, as administrator where applicable (same as double right click) |
| Left / Right (group header) | Collapse / expand the focused group, outside filtering |
| Alt+Enter | Show recent files for the selected application, or the first visible application when the filter has focus and no application is selected (Applications only) |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab, wrapping at either end |
| Alt+5 (Folders) | Select Git Extensions; press again while active to enable Fetch |
| F10 | Open Settings |
| Ctrl+N | Add shortcut |
| Ctrl+Shift+N | Add group or subgroup |
| Del | Remove the selected shortcut or group (confirmation required) |
| Ctrl+C | Open the copy editor for the selected shortcut |
| Ctrl+Left | Move the selected item earlier among siblings |
| Ctrl+Right | Move the selected item later among siblings |

These commands use the same action and selection rules as the toolbar buttons. Reordering remains unavailable while filtering or using Recent order. When the filter has keyboard focus, Del, Ctrl+C and Ctrl+Left/Right keep their standard text-editing behavior; press Tab or select a card to return to library commands. Settings and add commands are available even from the filter. Repeated key-down events do not repeat actions. When the filter has focus, Enter and Shift+Enter give priority to the selected visible shortcut, even when it is not first in the list. If no visible shortcut is selected (including a selected group header), they launch the first visible shortcut in display order, skipping group headers and hidden shortcuts. An empty result does nothing. Changing the filter still clears the previous selection. Outside the filter, they launch only the selected shortcut, never a group. Both Custom and Recent order follow these rules. Websites ignore Shift+Enter, and Explorer retains its ordinary non-elevated behavior. Both keyboard and mouse launches share the same validation, Windows Shell launch, error handling and hide-on-success behavior.

On Applications, Alt+Enter or Alt+double left-click reads the current user's Windows Jump List Recent category using IApplicationDocumentLists. Alt+Enter uses the same target selection as Enter: the selected visible application takes priority, otherwise the first visible application when the filter has focus, skipping group headers and hidden shortcuts. It opens a themed dialog only if the target application's ID can be identified and the list contains filesystem documents. Select a file with the arrow keys, double left-click or Enter to open it in the selected application, or double right-click or Shift+Enter to request administrator elevation. Escape closes the dialog; cancellation of elevation leaves it open. Successful launch closes the dialog and hides the launcher. No matching application, no selection outside the filter, or no recent files means no action. During the lookup, an animated busy overlay appears while Windows Shell queries run on a separate STA thread. Duplicate requests and other launcher actions are suppressed until the lookup completes. Escape still hides the launcher and discards the pending dialog; reopening does not start a second concurrent lookup.

Application identity is matched by an explicit AppUserModelID on a .lnk or by exact executable/shortcut matching against the Windows AppsFolder and installed Start-menu links. Ambiguous or unidentified applications are not guessed by name. Windows exposes only its automatically maintained Recent category through this API, not arbitrary application-internal history, custom Jump List categories, or the user's complete pinned list. Windows history settings and application support determine availability. The launcher does not scan other applications' history, parse private Jump List databases, or store recent filenames. Only filesystem documents are displayed (up to 100 destinations); unsupported virtual destinations and ambiguous commands are skipped. Missing files are reported at launch. For recent documents, the selected application's executable, existing arguments and working directory are used; a document path is appended as a separate argument. For classic .lnk application shortcuts, these properties are read without resolving or changing the shortcut. Regular shortcut launching is unchanged. Applications using custom document-opening protocols may not support this file-argument method. Elevation remains a standard Windows Shell request and is not guaranteed; no alternate retry is performed.

### Common features

All four shortcut-library tabs support the following functionality:

- Add, edit, and remove saved shortcuts. Edit a selected shortcut using the Edit button or F2.
- Display shortcuts in responsive, selectable cards with larger icons, names and short descriptions (or a target-path preview). Full names, descriptions and targets remain available in tooltips. Group headings span the available width; cards wrap to fit each monitor.
- Filter shortcuts by name, description, or tags using one shared search field for all four shortcut-library tabs. Results remain scoped to the current tab. Matching is case-insensitive and works in both Custom and Recent order.
- Organize shortcuts into named, expandable and collapsible groups, including nested groups (up to 64 levels).
- Create, rename, move, and remove groups. Select a group and use **+ Subgroup**, or select a parent in the group editor.
- Preserve a single custom order of shortcuts and groups among siblings. Use **Earlier** and **Later** or drag and drop; the order persists across restarts.
- Select a shortcut and click **Copy** to open a prefilled editor for a new shortcut. Saving creates a new ID; cancelling creates nothing and the original stays unchanged.
- Preserve saved shortcuts, descriptions, tags, nested groups, ordering, collapse state, and configuration between application restarts.

### Mouse interaction

| Interaction | Behavior |
| --- | --- |
| Single left click | Select the shortcut without opening or launching it. |
| Single right click | Select the shortcut without opening or launching it. |
| Double left click | Open or launch the selected shortcut normally. |
| Double right click | Open or launch the selected shortcut as administrator, where applicable (see tab-specific behavior below). |
| Alt+double left click | Show recent files for the clicked application (Applications only); do nothing if there are no recent files. On other tabs, retain normal double left-click behavior. |

A double click must be recognized on the same shortcut using the system double-click settings and must trigger at most one launch operation. Single clicks must never start a launch or display a UAC prompt.

Each shortcut contains:

| Field | Description | Required |
| --- | --- | --- |
| Name | User-defined display name. | Yes |
| Description | Short, user-defined text displayed with the shortcut. | No |
| Tags | Optional search keywords (for example, `work, SQL, development`). | No |
| Target | Folder path, file path, website URL, executable (.exe), or Windows shortcut (.lnk), depending on the tab. | Yes |
| Group | The group containing the shortcut, if assigned. | No |
| Open with | Saved application preference for folder and file shortcuts. | No (Explorer / Default) |
| Launch arguments | Optional Windows command-line arguments for .exe application shortcuts. | No |

The Add/Edit/Copy editor places the target first. In a new file or application editor, typing, pasting or browsing a path suggests the filename without its final extension. Changing the path refreshes an automatic name but preserves a manually chosen name. Folder names retain dots.

Removing a saved shortcut must never delete the original folder, file, or application. Removing a group promotes its immediate children to its parent (or root) at the removed group's position after confirmation. Nested subtrees and shortcuts are retained.

### Organizing the library

- Drag an item to the left or right half of another shortcut card to insert it before or after that shortcut. Group headers retain upper/lower drop regions for before/after.
- Drop an item in the center of a full-width group header to move it inside that group.
- Drop an item on the **Drop here to move to root** area to move it outside all groups in the current tab.
- The drop indicator shows the insertion edge or destination group. A group cannot be moved into itself or any descendant, and items cannot be moved across tabs.
- Reordering and drag-and-drop are disabled while a filter or Recent order is active. Filtering reveals matching shortcuts and their ancestor groups without changing saved expansion states.
- The original flat SQLite schema is migrated transactionally on startup. Existing shortcuts, IDs, descriptions, and groups are preserved. The initial display order is migrated from alphabetical order; subsequent ordering is manual. Schema version 2 adds nullable per-shortcut opening preferences to either existing schema version, without changing hierarchy or order. Schema version 3 adds nullable application launch arguments. Schema version 4 adds the optional last accepted launch timestamp without changing shortcut IDs, groups or manual ordering. Schema version 5 adds optional tags; existing shortcuts keep their metadata and have no tags until edited. Schema version 6 adds optional encrypted notes. Old databases and JSON archives without these fields retain their original launch behavior and start with no recorded launch history.

### Import and export

Use **Export** to save the four shortcut-library tabs' groups and shortcuts together with all launcher settings, including the Processes watch list, as a versioned JSON archive. Format version 3 includes names, descriptions, optional tags, encrypted private notes, targets, preferred opening applications, application launch arguments, nesting, ordering, expansion state, optional last launch timestamps, appearance, interface scale, background transparency, click-through, startup preferences, both global hotkeys, the Alt+Tab hiding preference, configured external application paths, and watched process executable paths, names and launch arguments. The format version remains 3. Notes are exported as Windows-user-bound DPAPI ciphertext, not portable plaintext. The target files and executables themselves are not included. Versions 1 and 2 remain supported and leave the receiving computer's settings unchanged. Earlier archives without launch timestamps, tags, private notes, the Alt+Tab preference or a process watch list remain compatible. Missing notes are empty; missing watch lists in version 3 settings default to empty. Recent history and encrypted notes are included in new exports and automatic pre-import backups.

Use **Import** to load an archive. Choose **Merge** to retain your current library and add imported copies (new IDs), or **Replace** to replace the entire library after an additional confirmation. Both modes restore settings from version 3 archives and apply the theme, scale, global hotkeys, Windows startup, Alt+Tab hiding preferences, background transparency, click-through and the archived process watch list immediately. A version 3 import replaces the watch list as part of settings restoration, even when the shortcut library is merged. Version 1 and 2 imports leave the watch list unchanged. Import does not start or stop watched processes. Each external application override is retained only if it resolves (including environment variables) to an existing absolute .exe file on this computer. Missing or invalid overrides are cleared, not replaced with the old local value or a guessed path. Blank fields retain the normal automatic detection behavior. Imported shortcuts themselves are not removed or launched.

Archives are validated before database changes; before either import mode, the current library and settings are automatically backed up in `%LOCALAPPDATA%\BadWolfLauncher\Backups`. A conflicting global hotkey or other settings registration failure prevents the library import. The SQLite library write is transactional; if it fails after the settings file was written, the previous settings and Windows registrations are restored where possible, and the backup is retained. The archive size limit is 32 MiB.

## 1. Folders

The Folders tab provides quick access to saved directory paths.

Each folder shortcut has its own **Open with** setting in the Add/Edit/Copy editor. Selecting the shortcut activates the matching radio button in the main window. The default for existing and new folder shortcuts is Explorer. A temporary toolbar change applies to the selected shortcut until it is deselected; only saving the editor changes the stored preference.

| Open with | Double left click | Double right click |
| --- | --- | --- |
| Explorer | Open the folder in Windows File Explorer. | Open normally; elevation is not supported. |
| Total Commander | Open the folder in Total Commander. | Launch Total Commander as administrator and open the folder. |
| Git Extensions | Browse the nearest Git repository; otherwise open the original folder in Explorer. | Request elevation for Git Extensions; non-repositories open normally in Explorer. |
| CMD | Open Command Prompt in the folder. | Open an elevated Command Prompt in the folder. |
| PowerShell | Open PowerShell in the folder. | Open an elevated PowerShell session in the folder. |

When Git Extensions is the active opening mode, the **Fetch** checkbox appears beside its radio button. Check it manually, double-click the Git Extensions radio button, or press Alt+5 again while Git Extensions is already active. Holding Alt+5 does not enable Fetch through keyboard auto-repeat. The checkbox is a temporary toolbar choice, cleared when selecting a different row, changing the filter or tab, changing the opening mode, or hiding the launcher. Switching Custom/Recent order retains it only if the keyboard target stays the same. It is not stored in settings, SQLite or exported archives. The checkbox also works for the implicit first result when Enter/Shift+Enter is pressed in the filter.

If Fetch is checked and the target is a confirmed repository, the launcher first runs `git fetch` (the repository's configured default remote/refspec) in the repository root, then opens Git Extensions only after Git returns success. Fetch runs with normal privileges even for an elevated Git Extensions launch; no pull or merge command is issued. An absolute PATH entry or a standard Git for Windows installation must supply git.exe. The launcher drains process output without logging it, uses existing credentials without interactive terminal prompts, and limits the operation to three minutes. A busy overlay prevents duplicate launches; Esc hides the launcher and cancels the fetch, without opening a stale Git Extensions window. A failed fetch leaves the launcher open with an error; uncheck Fetch to open the repository without it. Non-repository folders continue to open in Explorer and never fetch.

Git Extensions mode detects standard repositories, linked worktrees, submodules and bare repository layouts using read-only Git metadata. Selecting a nested folder opens the nearest repository root. Non-repositories and invalid metadata fall back to Explorer without resolving Git Extensions. For confirmed repositories, an unavailable Git Extensions installation or rejected launch is reported rather than silently retried. Configure its executable path in Settings if automatic discovery (App Paths, common installation directories, or absolute PATH entries) fails.

The selected program must open the target directory or use it as its working directory, as appropriate.

## 2. Files

The Files tab provides quick access to saved file paths.

Each file shortcut has its own **Open with** setting in the Add/Edit/Copy editor. Selecting the shortcut activates its matching radio button. When adding a new file shortcut, browsing for a file or typing/pasting an absolute file path queries its current Windows open association. If the associated executable is Notepad++, Firefox, or Visual Studio (including the Visual Studio version selector), the matching radio button is selected automatically; all other or unknown associations select Default. The user can override this choice before saving. Changing the target in a new editor refreshes detection; editing or copying an existing shortcut retains its saved preference. The Default mode continues to use the current Windows file association. A toolbar change is temporary and does not change the stored preference.

| Open with | Double left click | Double right click |
| --- | --- | --- |
| Default | Open with the Windows default application associated with the file type. | Request elevation for the associated application and open the file, where supported. |
| Notepad++ | Open the file in Notepad++. | Launch Notepad++ as administrator and open the file. |
| Firefox | Open the file in Mozilla Firefox. | Request an elevated Firefox launch with the file. |
| Visual Studio | Open the file in Microsoft Visual Studio. | Launch Visual Studio as administrator and open the file. |

Administrator-mode launching depends on the selected application's support for elevation and Windows file associations. If an elevated launch cannot be performed, report the limitation instead of silently opening the file without elevation.

## 3. Websites

The Websites tab provides quick access to saved URLs.

- Website cards display the site's favicon when a supported raster icon is available. The launcher discovers icons from the origin homepage's `rel="icon"` or Apple touch icon links, with `/favicon.ico` as a fallback. Only the origin (scheme, host and port) of the saved shortcut is used, not its saved page path, parameters or fragment. Requests go directly to the site and its declared icon hosts, without browser cookies or a third-party favicon lookup service. SVG-only icons fall back to the standard Windows website icon. Images load asynchronously when website cards are shown; failures leave the standard icon in place. In dark mode, predominantly dark transparent favicons receive a soft light backing inside their silhouette (including open cut-outs) with a thin antialiased rim. Icons whose original content reaches the bitmap boundary receive additional symmetric transparent padding, so the complete outline fits within the existing icon slot without clipping. Opaque colors and the outer transparent corners are preserved; bright or opaque logos and light-mode images remain unchanged. Theme-specific variants are generated from the cached bitmap in memory, without changing the original cache file or making additional HTTP requests. The local `%LOCALAPPDATA%\BadWolfLauncher\Favicons` cache stores up to 512 normalized PNG icons, reuses fresh icons for seven days, and retains an older icon if refresh fails. Failed lookups are retried after 30 minutes on a later view refresh during the current session. Multiple URLs for the same origin share an icon and in-flight request. The cache is disposable, independent of the database and excluded from JSON exports.

- Double left-clicking a website icon opens the URL in the default web browser. Keyboard launching uses the same path. The launcher keeps its foreground window until Windows Shell accepts the URL. It resolves the effective HTTP/HTTPS handler through Windows associations, identifies existing top-level windows by exact executable path, and grants the selected browser process foreground permission before the Shell request. If the launcher still owns foreground after acceptance, it requests activation of the verified browser window (restoring it if minimized), then hides and records launch history. A rejected request leaves the current search and selection unchanged. If Shell already changed foreground, the launcher does not override it; if no matching browser window is available, Windows handles activation normally. No simulated keystrokes or foreground-lock changes are used. A narrowly scoped Firefox remoting recovery, described above, may make one additional activation request to the same verified browser window after a persistent hidden-window transition. Windows and the browser ultimately control activation.
- Double right-clicking a website icon does not launch anything; administrator-mode launching is not applicable.
- Website shortcuts support names, optional short descriptions, filtering, and collapsible groups just like the other tabs.
- Administrator-mode launching is not required for websites.

## 4. Applications

The Applications tab provides quick access to executable programs.

| Interaction | Behavior |
| --- | --- |
| Double left click | Launch the application normally. |
| Double right click | Request an administrator-mode launch using Windows UAC. |
| Alt+double left click / Alt+Enter | Open the Recent Files selector for the application; do nothing if there are no supported recent documents. |

Application shortcuts support installed and portable programs, as well as existing Windows shortcut (.lnk) files. Use **Choose from Start menu** in the application editor to browse and filter classic shortcuts from the current user's and all-users Start menu Programs folders. This read-only picker stores the selected original shortcut path and suggests its name; it does not launch anything, resolve the executable, change Windows policies, or introduce a different launch mechanism. Packaged applications without .lnk shortcuts are not included. The application row displays the actual local .lnk's base icon without the Windows shortcut arrow, with a generic fallback if no icon is available. This is a display-only change; the original shortcut and Windows icon settings are not modified. A .lnk target is passed intact to the Windows Shell so Windows handles its target, arguments, working directory, and supported verbs. For .exe targets, enter optional **Launch arguments** (for example, `--profile "Work profile" --mode test`). The command-line string is preserved in SQLite, copies and JSON archives and passed to the existing normal/elevated shell launch. Extra arguments are not supported for .lnk targets, which keep their original arguments. Do not store passwords or secrets in launch arguments; they are not encrypted. Only select trusted shortcuts. Policy restrictions still apply; elevation is requested with the standard runas verb and is not guaranteed for every shortcut.

## Settings and persistence

- Configurable global keyboard shortcut for opening the main window, plus an independently enabled Ctrl+Alt+Win modifier chord.
- A persistent **Start BadWolfLauncher automatically with Windows** setting, enabled by default. Saving the setting adds or removes only the launcher's current-user registry Run value; no administrator privileges or application restart are required.
- Configurable executable paths for external applications, including Total Commander, Git Extensions, Notepad++, Firefox, and Visual Studio, when automatic detection is unavailable.
- Interface scale from 60% to 160% in 10% steps. Ctrl+mouse wheel adjusts the whole launcher and its owned editors, Ctrl+0 resets to 100%, and Settings → Interface scale allows choosing the saved percentage. Scaling uses WPF layout transforms and reflows the card grid rather than magnifying a fixed image. At high zoom or on smaller monitors, the header and toolbar can scroll independently so the library remains accessible. Windows-native dialogs and title bars keep their Windows scaling.
- Light and Dark appearance, switchable immediately using the header button or Settings → Appearance. The preference is stored in settings.json; Dark is the default when no theme is saved. Windows-native dialogs and title bars follow Windows appearance settings.
- **Hide launcher when pressing Alt+Tab** (Settings → Window behavior; off by default). When enabled, Alt+Tab or Alt+Shift+Tab while the main window is foreground hides it to the tray without blocking Windows task switching. Switching away by mouse or opening an owned editor does not hide the main window. The option uses the existing low-level keyboard hook.
- Local persistence of shortcuts, descriptions, tags, groups, and application settings.
- A conflicting or unavailable global shortcut must be reported without preventing access through the system tray.

## Launching and error handling

- Use standard Windows launching mechanisms and the `runas` verb for administrator-mode operations.
- When Windows refuses a launch, report the target, requested elevation mode, working directory and Win32 error code. Error 1260 (ERROR_ACCESS_DISABLED_BY_POLICY) indicates a policy restriction: compare the original shortcut's target and settings, review Windows AppLocker / CodeIntegrity event logs, and consult the administrator. Never retry a policy-denied launch through alternate processes or disable security policies.
- Respect Windows UAC prompts and handle cancelled elevation requests without crashing.
- Report missing folders, files, executables, invalid URLs, and failed launch attempts clearly.
- Handle paths containing spaces and non-ASCII characters correctly.
- External programs are optional dependencies and must be installed separately to use their corresponding launch modes.
- Failure to open a target must not terminate the launcher or silently change the selected launch mode.

## Technology stack

| Component | Technology |
| --- | --- |
| Language | C# |
| Framework | .NET 8 |
| Desktop UI | WPF |
| Architecture | MVVM |
| Shortcut and group storage | SQLite |
| Application settings | JSON |
| System tray | Windows NotifyIcon |
| Global keyboard shortcut | Win32 RegisterHotKey; modifier-only chord and foreground Win suppression share one low-level keyboard hook |
| Windows startup | Current-user registry Run entry |
| Administrator-mode launching | Windows Shell / UAC |

## Getting started

Requirements: Windows 10/11, Visual Studio 2022 (17.8 or later; the latest servicing release is recommended) with the .NET desktop development workload, a compatible .NET SDK (for example, .NET 8 or .NET 9), and the .NET 8 Desktop Runtime to run the application. The repository does not pin the SDK version; a newer compatible SDK can build the .NET 8 target framework. The project targets .NET 8 for Visual Studio 2022 compatibility. .NET 8 reached end of support on November 10, 2026; use the final available security patches and plan a future migration to a supported framework.

Open `BadWolfLauncher.sln` in Visual Studio and set `BadWolfLauncher` as the startup project, or use:

```powershell
dotnet build BadWolfLauncher.sln -c Release
dotnet run --project src/BadWolfLauncher -c Release
```

By default, the first run registers the executable for current-user Windows startup. Use Settings to disable or re-enable automatic startup. Open the tray icon or press **Ctrl+Alt+Space** (the configurable default) or **Ctrl+Alt+Win** to show the launcher. The latter is enabled by default, including for existing settings files, and can be disabled independently in Settings. Press Ctrl, Alt and either Windows key in any order, then release all chord modifiers to open the launcher once. Any other keyboard key held or pressed during that gesture (including Shift, F9 or O) cancels activation until all chord modifiers have been released. The additional shortcut uses the same low-level keyboard hook as Recent order on the normal interactive desktop; no keyboard Raw Input registration is used. This avoids the missed foreground low-level hook events observed when Raw Input and a low-level keyboard hook were registered in the same process. It retains only temporary pressed-key state and does not record keyboard input. Outside the launcher the hook observes the modifier-only shortcut without suppressing input. Inside the launcher a captured Win-first gesture remains reserved. If hook registration fails, the tray icon and an available native configurable hotkey remain usable. A configured hotkey must still be successfully registered with Windows; if it is reserved or already in use, choose a different combination. The launcher does not bypass a conflicting native registration. Change the hotkey and external application paths in Settings. The **Global hotkey key** list includes the grave/tilde (`` ` / ~ ``) and apostrophe/quote (`' / "`) OEM keys, using their Windows virtual-key codes. The printed characters depend on the active keyboard layout; configure Shift and the other modifiers separately. Exit using the tray menu.

Data is stored locally in `%LOCALAPPDATA%\BadWolfLauncher\shortcuts.db`, `settings.json`, and `daily-notes.json` (when daily notes have been saved). Back up these files while the launcher is closed. Before uninstalling, disable startup in Settings and exit the launcher. If the launcher is unavailable, remove the `BadWolfLauncher` value from `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` before uninstalling or deleting the executable.

Run the automated core and WPF smoke tests on Windows with:

```powershell
dotnet run --project tests/BadWolfLauncher.SmokeTests -c Release
dotnet run --project tests/BadWolfLauncher.UiSmokeTests -c Release
```

The smoke tests cover persistence, filtering, group removal, target validation, launch plans, elevation exceptions, nested group moves, ordering, copy identity, versioned library and settings archives, safe merging, missing external application paths, import rollback, per-shortcut launch preferences, and migration from the original flat and nested SQLite schemas. WPF smoke tests verify XAML loading, tree bindings, adaptive card layouts, keyboard navigation, the Recent Files dialog and asynchronous busy state, version display, bundled icon loading, settings editor persistence, and input contrast. Background transparency tests cover persisted settings and archive compatibility, slider and checkbox availability, live preview, cancellation and save, theme switching, hide/show, restart, rendered background alpha, opaque controls, and independent Alt+Tab behavior. Windows tests verify startup registration and removal using an isolated temporary registry key, never the real Run key, and register punctuation hotkeys against a temporary HWND. They also cover SQLite schema 4, 5 and 6 migration, tag persistence and search, the Alt+Tab gesture and window behavior, persisted launch history, Recent order across all four shortcut-library tabs, selected-shortcut priority and first-visible fallback for keyboard launching, group arrow navigation, and shared-hook gesture handling. The shared-filter tests cover all four tabs in Custom and Recent order, empty results, and preserved group expansion. Tab-navigation tests verify both cyclic directions, wrapping, numbered and numeric-keypad shortcuts, modifier isolation, retained queries, selection reset, and focus restoration. Keyboard launch tests also verify normal and elevated opening-mode overrides for unselected filtered folders and files, unchanged stored preferences, and Alt+Enter Recent Files lookup for the selected or first visible application, including an actual modal dialog with a controlled document provider. Git Extensions fetch tests cover checkbox visibility and reset rules, mouse and keyboard gestures (including numeric-keypad Alt+5 and repeat suppression), implicit filter targets, asynchronous fetch-before-open ordering, duplicate-launch suppression, failures, cancellation, elevation and Explorer fallback. A real Git fetch against a local test remote verifies that remote-tracking refs update without changing HEAD or the working tree; external application launch requests use controlled test adapters. External launch plans are checked without executing third-party applications. Website favicon tests use an isolated HTTP handler and temporary cache to verify origin-only discovery, declared and fallback icons, invalid responses, request sharing, offline disk-cache reuse and WPF card updates without real network access. Rendering tests verify dark-theme silhouette backing, transparent padding on all four sides, rounded contours for acute shapes, preservation of original pixels, and live theme switching without reloading the favicon. Website launch tests cover handler selection, foreground changes, launch cancellation and exceptions, preservation of a reopened launcher, accepted-launch history, bounded native focus observation and the one-shot Firefox remoting recovery policy. These use controlled test adapters rather than opening a real browser. The Firefox fix has also been confirmed on the affected user's Windows PC. The opt-in native integration tests (`BADWOLF_TEST_NATIVE_WIN_KEY=1`) inject tagged test events only on an isolated interactive Windows desktop, using a fallback guard to prevent unintended system shortcuts. They exercise left/right Win, configured Win-modified hotkeys and Ctrl+Alt+Win with the actual main window. The configured-hotkey test prefers Win+grave and selects another free Win combination if Windows reports error 1409; the exact Win+grave matching logic is always covered separately. The same opt-in native suite checks layered-window hit testing and background dismissal using two controlled overlapping test windows. It injects a mouse click only after confirming the foreground and target HWNDs, checks that the original click reaches the underlying window exactly once and hides the launcher, and verifies that blocked background clicks, opaque controls and ordinary focus changes do not dismiss it. The previous cursor position is restored. Actual application launching, UAC, physical global hotkey activation on the user's keyboard layout, native nonempty Jump Lists, tray interactions and multi-monitor behavior require manual Windows testing. External applications that reuse an existing process (especially Firefox with an active profile) may not open a new elevated window; packaged or broker-only file associations are rejected rather than silently falling back to normal mode.

The additional v0.7.0 tests cover DPAPI encryption and decryption of multiline notes, hidden-by-default editing, preservation of undecryptable ciphertext, SQLite and JSON archive persistence, and exclusion of notes from search. Process tests cover an initially empty watch list, settings persistence and validation, the running-process picker, executable-path matching, status and PID display, independent filtering, six-tab navigation, Delete and restart routing, graceful close, separate force-close confirmation, and removing a watch without stopping the process. A disposable child process verifies native identity checks, rejection of stale creation timestamps, and actual termination of only the verified child. Power menu tests use controlled callbacks and inspect non-forced Windows command plans without changing the CI runner's power or session state.

The v0.8.0 tests cover dated note persistence, empty draft exclusion, Jira-style duration validation, independent day navigation, archive search, filtered calendar dates, untouched versus edited blank-note deletion, and native caret geometry on empty lines at 60% zoom.

## 5. Processes

The Processes tab (Ctrl+5) starts with an empty watch list. Click **+ Process** (Ctrl+N) to choose from currently running, accessible processes owned by the current Windows user in the current session. A watched entry is identified by its absolute executable path, not by PID or a potentially ambiguous process name. The launcher itself and critical Windows processes are excluded. Entries persist after restart and are included in settings export/import. No process is automatically added or started.

The list shows the process name, executable path, current PID(s) and status (Running, Not responding, or Stopped / not detected). It refreshes every two seconds while the tab is visible and a watch list exists; F5 refreshes manually, and F3 focuses its independent filter.

**Close** or Del closes the selected entry's currently detected instances after confirmation; this does not remove the entry from the watch list. The launcher first requests a normal window close. If an instance has no closeable window or remains running, force termination requires a separate explicit confirmation because unsaved data may be lost. Only confirmed matching instances owned by the current user in the current session are targeted; PID creation time and path are checked again before each operation. **Restart / Start** closes the detected instances in the same manner and starts one new instance of the saved executable if none remains. Optional launch arguments may be configured when adding or editing a watch entry; the original process command line is not captured. No elevation or process-tree termination is performed. **Remove** removes the watch entry without affecting any process. Inaccessible processes may not be detected.

## Private shortcut notes

Every shortcut (Folders, Files, Websites and Applications) has an optional private multiline note in its editor. Click **Show / edit notes** to reveal or edit it; **Hide notes** conceals it again. The note can contain arbitrary text, including line breaks and credentials, and is never displayed on cards or included in search. Save applies edits, including clearing the note; Cancel leaves the stored note unchanged.

Notes are encrypted with Windows Data Protection API (DPAPI), scoped to the current Windows user, before SQLite storage. JSON archives and automatic backups contain only the encrypted payload. Notes can be restored under the same Windows account/profile with access to the original DPAPI keys; they may be unreadable on a different computer/account. If decryption fails, the original ciphertext is preserved when editing other shortcut fields. Copy and merge preserve the encrypted notes. This protects data at rest, not against software running as the same Windows user or someone viewing an explicitly revealed note; use a dedicated password manager for high-value credentials. SQLite schema 6 adds a nullable protected_notes field without modifying existing records. Legacy archives without notes remain compatible.

## Power and user session

The power-symbol button at the bottom right, immediately after the Zoom indicator, opens a themed menu above the footer. It provides **Shut down**, **Restart**, **Sleep**, **Hibernate**, **Switch user**, and **Sign out**. Open it with a mouse click or focus it and press Enter/Down; normal menu keyboard navigation and Escape remain available.

Shut down, Restart, and Sign out require a confirmation (No is the default); save open documents first. Shutdown and restart use the local Windows shutdown command with a zero timeout and no force flag; sign out uses the current-user logoff command. Sleep and Hibernate request the corresponding Windows power state without disabling wake events; hibernation must already be supported and enabled. Switch user disconnects the current Windows session without signing out, allowing another user to sign in on the local PC (in a remote session, this disconnects that session). Existing applications remain running in the switched session. Windows hardware, account privileges, and policy determine whether a requested operation is allowed. No automatic elevation, forced closure, remote shutdown, or power configuration changes are performed.

Requests are dispatched asynchronously, duplicate requests are blocked, and accepted actions hide the launcher. Cancellation or an error does not hide it; Windows errors are reported. This menu does not change shortcut launch history, settings, or keyboard shortcuts. Automated tests use injected request/confirmation callbacks and inspect command plans rather than shutting down, suspending or signing out the CI runner.

## Background transparency

Open Settings (F10) and adjust **Background transparency** using the percentage slider (0–100%, in 1% increments). The main-window backdrop changes immediately as a preview; cards, navigation, text panels, toolbar and dialogs keep their normal colors and opacity. 0% is fully opaque. At 100% the **Allow click-through on transparent background** checkbox becomes available. It is unchecked by default: the backdrop retains a single alpha level (1/255), blocking clicks on empty areas. When checked, the backdrop uses zero alpha and Windows passes mouse input through fully transparent pixels to the window behind it. Opaque cards, buttons, tabs, text panels and busy overlays still receive input. Reducing transparency below 100% clears and disables the checkbox; raising it again does not turn click-through on automatically. Both the checkbox and slider preview immediately and are saved or reverted together. When the foreground launcher is clicked through a transparent area, the original mouse click is delivered normally to the underlying window and the launcher hides to the tray. Clicks on opaque controls, ordinary focus changes, mouse movement, and mouse wheel input do not dismiss it. The Alt+Tab setting remains independent, and owned dialogs are not dismissed. The passive mouse observer is installed only while the launcher is visible and click-through is enabled, shares the dedicated native hook thread, and never suppresses or records mouse input. Click-through does not force the launcher to stay on top of other applications. Save commits the preference; Cancel, Escape or closing Settings without saving restores the last saved value. The preference is independent of the selected Light/Dark theme and zoom, is restored at startup, and is included in library/settings export and import. Older settings and version 3 archives without these fields use 0% transparency and click-through disabled; version 1/2 archives still leave current settings unchanged.

## UI readability

The interface uses custom Light and Dark WPF palettes, indigo navigation and primary actions, rounded controls, a compact header that wraps its actions on narrow layouts, a dense filter/action toolbar, and responsive shortcut cards with full-width group headers. Buttons, tab headers, radio buttons and the filter label show only their names; keyboard shortcuts appear in tooltips instead. The footer displays the current zoom percentage and provides a shortcut reference in its tooltip. Editor control sizes remain unchanged. Dynamic palette resources update existing windows and editors without restarting. The layout preserves the existing flattened list and selection model; it realizes all currently visible items rather than using the previous virtualized vertical panel. Collapsed groups and filtering reduce the number of rendered items. Text inputs, drop-down items, cards and group headers use explicit foreground/background pairs. Keep names, descriptions, editable text, caret, and selection text readable in normal, hover, selected, focused, and disabled states. Any future UI library or theme changes must be checked in both light and dark themes, including open drop-down lists and selected items; do not inherit incompatible foreground and background colors.

## Windows acceptance checklist

- [ ] Open Daily notes (Ctrl+6), enter multiline text and Jira durations, navigate dates, restart, and verify automatic persistence. Check calendar markers and the notes-only filter, archive search/month/duration filters and pagination, icon tooltips in both themes, Ctrl+Plus and confirmation rules for untouched versus edited drafts. Confirm the native caret is visible in empty lines at the user's zoom and display DPI.

- [ ] Add and reveal private multiline notes, confirm Save/Cancel and copy behavior, restart and export/import under the same Windows account; verify that notes are excluded from search and not stored as plaintext. Test an unreadable encrypted note without losing the ciphertext.
- [ ] Open Processes (Ctrl+5) with an empty list; add a running user application from the picker, verify statuses/PIDs and refresh, filter independently, close with Del, restart with configured arguments, and remove without closing. Verify confirmations, cancellation, multiple instances, and persistence after restarting the launcher.

- [ ] Open the bottom-right power menu in Light and Dark themes at different zoom levels. Confirm all six actions are available, Escape closes the menu, cancelling shutdown/restart/sign-out performs no operation, and each accepted action invokes the corresponding Windows behavior (save open work first). Verify sleep/wake, hibernate/resume if enabled, switch user without signing out, and normal error handling when a policy blocks an action.

- [ ] On Applications, Alt+Enter and Alt+double left-click on an application with a Windows Recent list display its documents in most-recent order. Verify Alt+Enter from the filter with no selection uses the first visible application, prefers a selected non-first application, respects Custom/Recent order and does nothing with no matches; outside the filter it requires selection. Verify keyboard and mouse opening in the correct application, elevation cancellation, successful hide, empty Recent list behavior, and unchanged normal double-click behavior on other tabs. During a slow lookup, verify the busy indicator animates, repeated gestures do not start extra lookups, and Escape hides the launcher without a delayed dialog. Check both direct executables and classic Start-menu shortcuts. Windows/app-specific custom history is outside this feature.

- [ ] Startup registration and hidden launch after signing in. Disable startup in Settings, restart the launcher and verify that it remains disabled; re-enable startup and confirm the registry registration is restored.
- [ ] Confirm the header shows the current assembly version and the wolf icon appears in the header, Explorer and Windows system tray at normal and high DPI.
- [ ] Tray show/hide/exit, single-instance protection and configurable global hotkeys (including conflicts). Verify Ctrl+Alt+Win with either Windows key, in different press/release orders, while held, after release, and after disabling/re-enabling it. The launcher must open only after all three modifiers are released. Verify that Ctrl+Alt+Win+F9, Ctrl+Alt+Win+O, additional Shift, and quick extra-key taps never open the launcher; ensure other shortcuts and the existing configurable hotkey remain usable.
- [ ] Select the grave/tilde or apostrophe/quote key in Settings, configure modifiers, save, reopen Settings, and verify the corresponding global hotkey on the active keyboard layout. In particular, verify Win+grave opens the hidden launcher, activates it from another application, and does not change order when the main window is active. Verify a non-Win hotkey still opens the launcher and an unavailable combination reports a conflict.
- [ ] Press left and right Win alone in the foreground launcher; Start must not open and the order must switch once per tap, even if the key is held. Confirm all four shortcut-library tabs show most-recent launches first, including entries in collapsed groups; no-match filtering, cancelled launches, persisted history after restart, return to custom group order, and disabled reordering. Confirm Win opens Start normally outside the main window (including modal dialogs) and modifier-first system shortcuts remain usable. Repeat after hiding/reopening, activating another application, and loading a large library. If running a previously installed release, exit its tray process before starting the rebuilt version. A Win-first chord inside the launcher must not toggle the order or launch another shortcut.
- [ ] Full-screen display on monitors with different DPI settings; ESC hides the window.
- [ ] Verify the compact header and toolbar leave room for cards at 100% zoom, and wrap or scroll at high zoom. Test F10, Ctrl+N, Ctrl+Shift+N, Del, Ctrl+C and Ctrl+Left/Right, including disabled actions, delete confirmation and native text editing in the filter. Confirm keyboard combinations appear in tooltips, not next to visible labels.
- [ ] Alt+1–5 select folder opening modes, Alt+1–4 select file opening modes, including from the filter without a selected shortcut. Verify Enter and Shift+Enter launch the first visible result using the chosen mode (including a real Git repository with Alt+5); the saved shortcut preference stays unchanged, and changing the target restores its own mode. Other tabs and unavailable mode numbers are unaffected.
- [ ] Ctrl+mouse wheel zooms in/out without ordinary scrolling, Ctrl+0 resets, Settings offers the saved scale, and main and owned editor layouts remain usable on compact and high-DPI displays.
- [ ] Ctrl+1–6 switch tabs (including from the filter); Ctrl+Tab cycles forward and Ctrl+Shift+Tab cycles backward, wrapping at both ends. Verify both order modes, retained shared filter, focus restoration when switching from a card, and empty results. Plain Tab/Shift+Tab retain normal focus navigation and plain numbers can be typed. F2 edits the selected shortcut; F2 without a selection does nothing. F3 focuses and selects the filter. Down enters the visible shortcut grid; arrows move between cards, preserve filter text, respect collapsed groups and scroll off-screen selections into view. Left/Right on a selected group header collapses/expands it without moving focus; repeat the same key and confirm it is idempotent, and verify filtering leaves matching descendants visible. Opening the launcher clears and focuses the filter. Switching tabs preserves the shared shortcut-library query and focuses the active tab's filter; editing or clearing the query in a library tab applies to the other library tabs, while the Processes filter is independent. Shortcut CRUD, descriptions, tags and groups survive restart.
- [ ] Single clicks select; double clicks launch once; clicking two different rows does not launch. With a shortcut selected, Enter and Shift+Enter match the corresponding double-click behavior (including websites, Explorer, elevation and cancellation); verify Enter and Shift+Enter from the filter prioritize a selected visible shortcut in both Custom and Recent order and fall back to the first visible shortcut only without a shortcut selection (including nested groups, hidden entries, a selected group header, filter changes and no matches), a held Enter does not repeat the launch, and opening from the tray/hotkey clears and focuses the filter, while switching tabs preserves and focuses the shared query in both order modes.
- [ ] Open the Websites tab with several sites, including duplicate origins, a custom declared PNG/ICO, an unavailable site and a site without a supported icon. Confirm cards update without blocking the interface, filtering or changing selection; verify a dark transparent logo (for example GitHub) is legible in dark mode, keeps a transparent outer margin, and returns to its original image when switching back to light mode; icons are reused in Recent order and after restart, edited URLs do not retain another site's icon, and unavailable sites keep the generic icon.
- [ ] Open websites using Enter and double left-click with the default browser already running, minimized, and closed. Confirm the launcher requests browser foreground before hiding, the browser receives keyboard focus without another click when Windows permits activation, and a rejected launch preserves the previous search/selection. Verify switching to another application does not trigger a late browser activation; inspect WEB records in the diagnostic log if focus is not transferred. For a focus-loss reproduction, leave the browser untouched for at least eight seconds after opening the website so the trace can identify the final foreground and keyboard-focus state. Verify Firefox with one visible window: the hidden remoting window must not retain keyboard focus after the recovery attempt; Ctrl+L must work without clicking. Verify recovery does not override an unrelated foreground change or choose between multiple browser windows. Verify other shortcut kinds retain their normal launch order.
- [ ] Create nested groups, reorder with Up/Down and drag-and-drop, move groups and shortcuts between groups and root, reject cyclic moves, preserve the order after restart.
- [ ] Verify several cards fit on wide displays, the grid reflows on narrower displays, group headers and nesting remain distinct, and card left/right drop indicators agree with the resulting order.
- [ ] Copy a shortcut, edit its copy, save or cancel without modifying the original.
- [ ] Create and edit tags on all four shortcut-library tabs; verify copied shortcuts retain tags, case-insensitive name/description/tag searches find the intended shortcuts in both Custom and Recent order, matching descendants remain visible in collapsed groups, clearing tags removes them from search, and tags survive restart and JSON export/import. Upgrade a schema 4 database and import a legacy archive without tags; verify the existing library remains intact.
- [ ] With Hide launcher when pressing Alt+Tab disabled, switch applications and verify the launcher remains visible. Enable it and test Alt+Tab and Alt+Shift+Tab from the foreground main window; Windows must switch apps normally and the launcher must hide to the tray. Reopen using the configured shortcut, verify the filter resets, and confirm the preference survives restart. Mouse-driven focus changes and Alt+Tab from an owned editor must not dismiss the launcher.
- [ ] Export all tabs and settings, then import using both Merge and Replace; confirm hierarchy, backup, immediate theme/scale/hotkey/startup changes, and blank external application fields for missing paths. Import a version 1 or 2 archive and confirm current settings are retained. Verify a conflicting hotkey prevents library changes.
- [ ] Text fields and open drop-down lists remain readable, including selected text, highlighted items, and disabled controls; selected shortcut names and descriptions remain visible. In particular, select part of a name with the mouse or Shift+arrow and verify all selected characters are still readable.
- [ ] Normal and elevated launches for each supported program, including missing targets, invalid associations, Windows shortcut (.lnk) targets, policy-denied launches, and cancelled UAC.
- [ ] Browse Start menu shortcuts for current user and all users; filter by name, select a trusted shortcut for a permitted application, save and verify that the original .lnk path is retained and its application icon is displayed without the shortcut arrow.
- [ ] Verify target-first editors, automatic names without file extensions, manual name preservation, and quoted .exe launch arguments in normal/elevated launches, after editing, copying, restarting and importing an archive.
- [ ] Switch Light/Dark from the header and Settings, reopen editors and dropdowns, restart, and verify appearance persistence.
- [ ] Adjust Background transparency in Settings at 0%, 50% and 100% over another application, in both themes. Verify live preview, readable opaque controls, and click-through disabled below 100%. At 100%, toggle click-through: empty pixels must reach the underlying window only when enabled, hiding the foreground launcher to the tray on that click, while opaque launcher controls remain clickable without dismissal. Confirm ordinary focus changes and Alt+Tab with its hide preference disabled do not dismiss the launcher, and owned editors stay open. Verify reducing the slider automatically clears the option, raising it again does not re-enable it, and Cancel/Escape/close rollback, Save and restart persistence, and export/import cover both settings. Check full-screen positioning, keyboard and mouse interaction, global hotkey, hide/show, and owned dialogs on different-DPI displays.
- [ ] Open a Git repository, nested directory, worktree and ordinary folder using Git Extensions mode in normal and elevated modes; verify non-repositories use Explorer. Verify Fetch visibility, manual checking, double-click on the Git Extensions radio, first and repeated Alt+5 (including numeric keypad), held-key suppression, selection/filter/tab/hide resets, and the implicit first filtered result. With Fetch checked, verify successful git fetch precedes opening Git Extensions, errors leave the launcher open, Esc cancels without a delayed launch, and ordinary folders never fetch.
- [ ] Save different Open with preferences for files and folders; verify the selected toolbar radio, temporary override, copy, persistence after restart, and import/export.
- [ ] Add file shortcuts using Browse and pasted paths with different Windows default associations; verify automatic radio selection, manual override before saving, fallback to Default, and preservation of existing and copied preferences.

## Development roadmap

- [x] Create the GitHub repository.
- [x] Document the initial functional requirements.
- [x] Create the solution and WPF application.
- [x] Implement system tray integration, automatic startup, and global keyboard shortcut handling.
- [x] Implement the full-screen interface and four-tab keyboard navigation.
- [x] Implement shortcut management, optional descriptions, and filtering.
- [x] Implement expandable and collapsible groups.
- [x] Implement folder, file, website, and application launching.
- [x] Implement administrator-mode launching and external application configuration.
- [x] Implement persistent storage and settings.
- [x] Pass the automated Windows Release build, NuGet audit and core/WPF smoke tests.
- [x] Publish the initial v0.1.0 release.
- [x] Implement selected-shortcut priority and first-visible fallback for keyboard launching, group arrow navigation and persistent Recent order.
- [x] Implement optional Alt+Tab hiding, shortcut tags and extended filtering.
- [x] Publish v0.3.0.
- [x] Correct Enter/Shift+Enter selection priority and implement website foreground handoff and bounded Firefox remoting recovery.
- [x] Confirm the reported Firefox focus-loss fix on the affected Windows PC.
- [x] Publish v0.3.1.
- [x] Implement website favicon discovery, local caching, dark-theme contrast and unclipped outlines.
- [x] Publish v0.4.0.
- [x] Preserve a shared filter across tab switches in both order modes.
- [x] Fix Open with overrides and Alt+Enter for implicit filter targets.
- [x] Publish v0.4.1.
- [x] Implement forward and backward cyclic tab navigation with Ctrl+Tab and Ctrl+Shift+Tab.
- [x] Publish v0.4.2.
- [x] Implement optional Git fetch before opening Git Extensions, with temporary toolbar controls and cancellation.
- [x] Publish v0.5.0.
- [x] Implement adjustable main-window background transparency with live Settings preview, optional click-through at 100%, and automatic dismissal after a click-through.
- [x] Implement the footer power and user-session menu with confirmation and asynchronous Windows requests.
- [x] Add encrypted private shortcut notes and the explicitly managed Processes watch list.
- [x] Publish v0.6.0.
- [ ] Complete outstanding manual Windows acceptance checks and publish v0.7.0 if not already released.
- [x] Add Daily notes with dated storage, custom calendar, archive, Jira durations and native-caret zoom fix.
- [ ] Complete outstanding v0.8.0 manual Windows acceptance checks and publish v0.8.0.

