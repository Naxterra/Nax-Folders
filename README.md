# Nax-Folders

A desktop organizer for Windows 10 and 11. Nax-Folders groups Explorer's desktop icons into translucent boxes called fences.

## Features

- **Fences** can be moved, resized, colored, made more or less transparent and rolled up to the title bar. Free-positioned frames fit complete icon cells with consistent padding. Right-click the title or empty space inside a fence for its menu; individual icons keep Explorer's menus. Rolled-up fences can expand on hover.
- **Edge and corner snapping** aligns moved fences to nearby monitor work-area edges, including above the taskbar. Icons follow a cached drag preview and keep their fence membership when boxes overlap.
- **Scrolling** keeps fences at the size you choose. Use the mouse wheel or drag the scrollbar to reach additional rows. Scroll positions are saved with each monitor layout.
- **Draw a fence.** Drawing a selection rectangle on the empty desktop offers to create a fence right there, either with the selected loose icons in their desktop order or empty.
- **Apps and Games** can be separated using local shortcut targets and game-launch links. Automatic categorization can handle new desktop items, and a layout snapshot is saved before separating existing items.
- **Matching category layout** gives Apps and Games the same columns, rows and frame size while keeping their monitor anchors. Use "Match Apps and Games layout" in a fence or tray menu. New category fences use one shared default layout.
- **OLED mode** uses dark fence colors and softer titles, fades fences and desktop icons after one minute of inactivity, and hides them after ninety seconds. Desktop input restores them. Wallpaper and taskbar appearance remain Windows settings.
- **Sorting rules.** New desktop items go into the right fence by file type, name pattern, kind (files, folders, shortcuts) or age. Rules apply only to new items and to loose icons when asked, so an icon the user placed by hand is never moved again.
- **Organize desktop automatically** creates fences and rules for the kinds of items on the desktop (programs, folders, documents, pictures, music and videos, archives and installers) and sorts the loose icons into them.
- **Layouts per monitor setup.** Fence and icon positions are kept separately for each monitor arrangement. Unplugging a monitor or changing the resolution moves fences to sensible places, and the old arrangement comes back when the old setup returns.
- **Saved layouts** can be stored by name and restored later.
- **Undo and redo** for layout changes through the tray menu.
- **Quick hide.** A double-click on the empty desktop hides all icons and fences; fences marked "stay visible" remain.
- **Explorer icons remain real shell items.** Explorer handles their context menus, opening, renaming, clipboard operations and file drag and drop.
- **First start keeps the arrangement.** The icon positions Explorer used are taken over, so nothing jumps around.

The interface is in German or English, following the Windows display language.

Tab and folder-portal models remain in the core library, but the current native desktop UI does not expose them.

## How it works

A native C++ module runs on Explorer's desktop thread. Fence backgrounds use a separate layer, leaving ordinary icon paints to Explorer. Cached icon pixels preserve glyph colors and provide the moving fence preview. The WPF controller manages layout, settings, categorization and synchronization. Layout changes reposition desktop icons without moving or renaming their files.

Explorer's "Show desktop icons" setting is not changed. The module stops drawing and restores normal icon visibility when the controller exits. It also watches the controller's lifetime so it can detach after an unexpected exit. Content-named module copies allow updates without replacing a DLL still loaded in Explorer.

Item icons, thumbnails, context menus, renaming and drop targets all come from the Windows shell, so file operations behave exactly like in Explorer, including the Recycle Bin, undo in Explorer and conflict dialogs.

## Data

- Layout: `%LOCALAPPDATA%\NaxFolders\layout.json`, with `layout.json.bak` from the previous save. Each save first writes `layout.json.tmp` and then swaps it in.
- Kept copies: a damaged layout file is kept as `layout.damaged-<date>.json`, and a damaged backup as `layout.backup.damaged-<date>.json`. A layout saved by a newer version is kept as `layout.v<version>-<date>.json` before this version saves over it.
- Log: `%LOCALAPPDATA%\NaxFolders\log.txt`. When it grows too large, the previous part is kept as `log.old.txt`.
- Explorer module: Explorer loads copies of `NaxFolders.Shell.dll` from `%LOCALAPPDATA%\NaxFolders\shell\`, so the installed file can be updated while Explorer runs. Uninstalling removes this folder; a copy that Explorer still holds is removed at the next sign-in.
- Autostart: the value `Nax-Folders` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, set in the settings or by the installer.

## Building

The projects target the .NET SDK specified in `global.json` and use WPF. Building the native module also requires Visual Studio Build Tools with the MSVC x64 tools and Windows SDK. The app build invokes `scripts/build-shell.ps1` when native sources change.

```powershell
dotnet build Nax-Folders.slnx -c Release -p:Platform=x64
dotnet run --project tests\NaxFolders.Core.Tests -c Release
pwsh -NoProfile -File scripts\test-shell.ps1
pwsh -NoProfile -File scripts\build-installer.ps1
```

The installer needs Inno Setup 7 at `%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe` (`winget install JRSoftware.InnoSetup.7`). It installs for the current user without administrator rights.

Command line options of `Nax-Folders.exe`:

- `--exit` asks the running copy to end and waits for it.
- `--match-category-layouts` matches the Apps and Games layout, saving the previous arrangement first. It also works while the app is running.

## Projects

- `src/NaxFolders.Core` holds the layout model, storage, sorting rules, monitor setups, snapping and undo. It has no user interface.
- `src/NaxFolders` is the WPF controller, shell bridge, dialogs, menus and tray icon.
- `src/NaxFolders.Shell` is the native Explorer renderer and drag handler.
- `tests/NaxFolders.Core.Tests` is a console test runner for the core library.
- `tests/NaxFolders.Shell.Tests` exercises native rendering, cached pixels, clipping, drag pacing, ownership, snapping and OLED restoration in private test windows.

## License

This software is under the Nax Source-Available License 1.0. You may install and use the official release builds, privately and at work, and you may read the source code. Modifying the software, redistributing it and selling it need the written permission of the owner. See [LICENSE](LICENSE).
