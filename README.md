# BadWolfLauncher

BadWolfLauncher is a customizable Windows desktop launcher that provides quick access to frequently used folders, files, websites, and applications from a single full-screen interface.

It is designed to run in the background in the Windows system tray and to be accessible at any time using a configurable global keyboard shortcut.

> **Project status:** Planning and requirements definition. The features described below are planned for the initial implementation and are not yet available.

## General behavior

- Automatically enable startup with Windows and launch directly into the system tray without showing the main window.
- Open the main window in full-screen mode using the system tray icon or a configurable global keyboard shortcut.
- Press `Esc` in the main window to hide it and return to the system tray without terminating the application.
- Provide an explicit Exit command in the tray menu to terminate the application.
- Provide a settings interface for changing the global shortcut and configuring paths to supported external programs when needed.
- Keep the launcher running with normal user privileges. Request elevation only for individual launch operations that require it.

## Main window

The main window contains four tabs. Each tab is accessible by clicking its header or pressing the corresponding number key.

| Key | Tab | Purpose |
| --- | --- | --- |
| `1` | Folders | Open frequently used directories. |
| `2` | Files | Open frequently used files. |
| `3` | Websites | Open saved website URLs. |
| `4` | Applications | Launch installed or portable applications. |

Number-key navigation must not interfere with typing in filters, settings, or entry-editing fields.

### Common features

All four tabs support the following functionality:

- Add, edit, and remove saved shortcuts.
- Display shortcuts as selectable icons with their names and optional short descriptions.
- Filter shortcuts by name using a search field at the top of the tab.
- Organize shortcuts into named, expandable and collapsible groups.
- Create, rename, and remove groups, and move shortcuts between groups.
- Preserve saved shortcuts, descriptions, groups, and configuration between application restarts.

### Mouse interaction

| Interaction | Behavior |
| --- | --- |
| Single left click | Select the shortcut without opening or launching it. |
| Single right click | Select the shortcut without opening or launching it. |
| Double left click | Open or launch the selected shortcut normally. |
| Double right click | Open or launch the selected shortcut as administrator, where applicable (see tab-specific behavior below). |

A double click must be recognized on the same shortcut using the system double-click settings and must trigger at most one launch operation. Single clicks must never start a launch or display a UAC prompt.

Each shortcut contains:

| Field | Description | Required |
| --- | --- | --- |
| Name | User-defined display name. | Yes |
| Description | Short, user-defined text displayed with the shortcut. | No |
| Target | Folder path, file path, website URL, or executable path, depending on the tab. | Yes |
| Group | The group containing the shortcut, if assigned. | No |

Removing a saved shortcut must never delete the original folder, file, or application. Removing a group must not silently delete its saved shortcuts.

## 1. Folders

The Folders tab provides quick access to saved directory paths.

A radio-button selector at the top of the tab determines how the selected folder is opened.

| Open with | Double left click | Double right click |
| --- | --- | --- |
| Explorer | Open the folder in Windows File Explorer. | Open normally; elevation is not supported. |
| Total Commander | Open the folder in Total Commander. | Launch Total Commander as administrator and open the folder. |
| CMD | Open Command Prompt in the folder. | Open an elevated Command Prompt in the folder. |
| PowerShell | Open PowerShell in the folder. | Open an elevated PowerShell session in the folder. |

The selected program must open the target directory or use it as its working directory, as appropriate.

## 2. Files

The Files tab provides quick access to saved file paths.

A radio-button selector at the top of the tab determines which application opens the selected file.

| Open with | Double left click | Double right click |
| --- | --- | --- |
| Default | Open with the Windows default application associated with the file type. | Request elevation for the associated application and open the file, where supported. |
| Notepad++ | Open the file in Notepad++. | Launch Notepad++ as administrator and open the file. |
| Firefox | Open the file in Mozilla Firefox. | Request an elevated Firefox launch with the file. |
| Visual Studio | Open the file in Microsoft Visual Studio. | Launch Visual Studio as administrator and open the file. |

Administrator-mode launching depends on the selected application's support for elevation and Windows file associations. If an elevated launch cannot be performed, report the limitation instead of silently opening the file without elevation.

## 3. Websites

The Websites tab provides quick access to saved URLs.

- Double left-clicking a website icon opens the URL in the default web browser.
- Double right-clicking a website icon does not launch anything; administrator-mode launching is not applicable.
- Website shortcuts support names, optional short descriptions, filtering, and collapsible groups just like the other tabs.
- Administrator-mode launching is not required for websites.

## 4. Applications

The Applications tab provides quick access to executable programs.

| Interaction | Behavior |
| --- | --- |
| Double left click | Launch the application normally. |
| Double right click | Request an administrator-mode launch using Windows UAC. |

Application shortcuts support installed and portable programs. Each shortcut refers to the executable to be launched.

## Settings and persistence

- Configurable global keyboard shortcut for opening the main window.
- Automatic registration for startup with Windows under the current user account.
- Configurable executable paths for external applications, such as Total Commander, Notepad++, Firefox, and Visual Studio, when automatic detection is unavailable.
- Local persistence of shortcuts, descriptions, groups, and application settings.
- A conflicting or unavailable global shortcut must be reported without preventing access through the system tray.

## Launching and error handling

- Use standard Windows launching mechanisms and the `runas` verb for administrator-mode operations.
- Respect Windows UAC prompts and handle cancelled elevation requests without crashing.
- Report missing folders, files, executables, invalid URLs, and failed launch attempts clearly.
- Handle paths containing spaces and non-ASCII characters correctly.
- External programs are optional dependencies and must be installed separately to use their corresponding launch modes.
- Failure to open a target must not terminate the launcher or silently change the selected launch mode.

## Planned technology stack

| Component | Technology |
| --- | --- |
| Language | C# |
| Framework | .NET 10 LTS |
| Desktop UI | WPF |
| Architecture | MVVM |
| Shortcut and group storage | SQLite |
| Application settings | JSON |
| System tray | Windows NotifyIcon |
| Global keyboard shortcut | Win32 RegisterHotKey |
| Windows startup | Current-user registry Run entry |
| Administrator-mode launching | Windows Shell / UAC |

The technology stack is proposed for the initial implementation and may be refined during development.

## Development roadmap

- [x] Create the GitHub repository.
- [x] Document the initial functional requirements.
- [ ] Create the solution and WPF application.
- [ ] Implement system tray integration, automatic startup, and global keyboard shortcut handling.
- [ ] Implement the full-screen interface and four-tab keyboard navigation.
- [ ] Implement shortcut management, optional descriptions, and filtering.
- [ ] Implement expandable and collapsible groups.
- [ ] Implement folder, file, website, and application launching.
- [ ] Implement administrator-mode launching and external application configuration.
- [ ] Implement persistent storage and settings.
- [ ] Test the application on Windows and prepare the initial release.
