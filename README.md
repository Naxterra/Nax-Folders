# Nax-Folders

A desktop organizer for Windows 10 and 11 in the spirit of Stardock Fences. Nax-Folders groups desktop icons into translucent boxes called fences, and it adds what Fences lacks or charges extra for.

## Features

- **Fences** hold desktop icons in a box with a title bar. They can be moved, resized, colored, made more or less transparent, given their own icon size and rolled up to the title bar with a double-click. A rolled-up fence opens while the mouse is over it.
- **Draw a fence.** Drawing a selection rectangle on the empty desktop offers to create a fence right there, either with the selected loose icons in their desktop order or empty.
- **Tabs.** A fence can hold several tabs, so related groups share one box. Fences can be stacked into each other as tabs, and a tab can be detached into a fence of its own.
- **Folder portals.** A tab or fence can show any folder live, such as Downloads or a project folder. Double-clicking a subfolder opens it inside the portal, with a back arrow; Ctrl+double-click opens it in Explorer. Dropping files onto a portal moves or copies them into that folder, exactly like Explorer.
- **Sorting rules.** New desktop items go into the right fence by file type, name pattern, kind (files, folders, shortcuts) or age. Rules apply only to new items and to loose icons when asked, so an icon the user placed by hand is never moved again.
- **Organize desktop automatically** creates fences and rules for the kinds of items on the desktop (programs, folders, documents, pictures, music and videos, archives and installers) and sorts the loose icons into them.
- **Layouts per monitor setup.** Fence and icon positions are kept separately for each monitor arrangement. Unplugging a monitor or changing the resolution moves fences to sensible places, and the old arrangement comes back when the old setup returns.
- **Saved layouts** can be stored by name and restored later.
- **Undo and redo** for every layout change (Ctrl+Z and Ctrl+Y).
- **Quick hide.** A double-click on the empty desktop hides all icons and fences; fences marked "stay visible" remain.
- **Explorer behaviour is kept.** Items have the full Explorer context menu, drag and drop works with Explorer windows in both directions, Delete, F2, Enter, Alt+Enter, Ctrl+C, Ctrl+X and Ctrl+V work as in Explorer, and the desktop menu keeps the shell's own entries such as New, Display settings and Personalize.
- **First start keeps the arrangement.** The icon positions Explorer used are taken over, so nothing jumps around.

The interface is in German or English, following the Windows display language.

## How it works

Nax-Folders draws the desktop itself. While it runs, it hides the window that draws Explorer's desktop icons and shows the same items in one transparent window per monitor, which sits directly above the wallpaper and below every other window. Nothing is injected into Explorer, and no file is moved or hidden: fences only record which desktop item belongs where.

Explorer's "Show desktop icons" setting is never changed. Hiding the icon window is not stored anywhere, so Explorer shows its icons again by itself after a restart. When Nax-Folders ends, it shows them again at once. A small watcher process does the same if Nax-Folders is killed or crashes, and the uninstaller does it as well.

Item icons, thumbnails, context menus, renaming and drop targets all come from the Windows shell, so file operations behave exactly like in Explorer, including the Recycle Bin, undo in Explorer and conflict dialogs.

## Data

- Layout: `%LOCALAPPDATA%\NaxFolders\layout.json`, with `layout.json.bak` from the previous save. A damaged file is kept as `layout.damaged-<date>.json`.
- Log: `%LOCALAPPDATA%\NaxFolders\log.txt`.
- Autostart: the value `Nax-Folders` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, set in the settings or by the installer.

## Building

The projects target the installed .NET SDK (see `global.json`) and use WPF.

```powershell
dotnet build Nax-Folders.slnx -c Release
dotnet run --project tests\NaxFolders.Core.Tests
pwsh -NoProfile -File scripts\build-installer.ps1
```

The installer needs Inno Setup 7 at `%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe` (`winget install JRSoftware.InnoSetup.7`). It installs for the current user without administrator rights.

Command line options of `Nax-Folders.exe`:

- `--exit` asks the running copy to end and waits for it.
- `--restore-icons` shows Explorer's desktop icons again.

## Projects

- `src/NaxFolders.Core` holds the layout model, storage, sorting rules, monitor setups, snapping and undo. It has no user interface and is fully covered by the tests.
- `src/NaxFolders` is the WPF app: the desktop surfaces, fences, shell interop, menus and the tray icon.
- `tests/NaxFolders.Core.Tests` is a console test runner for the core library.
