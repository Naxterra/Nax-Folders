# Changelog

## 0.1.17

- Switched the behind-`SHELLDLL_DefView` fence backdrop to DirectComposition with a premultiplied-alpha DXGI composition swap chain (`WS_EX_NOREDIRECTIONBITMAP`) so fences render visibly behind desktop icons and above the wallpaper `WorkerW` on Windows 11 24H2, 25H2, and 26H2 (`Progman` with `WS_EX_NOREDIRECTIONBITMAP`).
- Added automatic Direct3D/DirectComposition device-loss recovery, swap-chain resize handling, and cleanup of any orphaned `NaxFoldersDesktopBackdrop` windows left under `SHELLDLL_DefView` or `Progman` from earlier sessions.

## 0.1.16

- Moved the native fence backdrop to a layered sibling directly below `SHELLDLL_DefView` (above the wallpaper `WorkerW`) so DWM composites Explorer's native icons, labels, and selection highlights cleanly over fences without copying icon pixels into the backdrop.
- Switched normal Explorer paints behind `SHELLDLL_DefView` to pure native pass-through, eliminating icon dimming, ghosted label fragments, and selection-indicator corruption across rows of desktop icons.
- Added automatic Z-order anchoring when `SHELLDLL_DefView` moves, resizes, or reorders, on-demand fence icon capture for drag previews via `WM_PRINTCLIENT`, and layout invalidation on item focus and selection changes for buffered OLED fade frames.

## 0.1.15

- Icons whose bounding rectangles resize during a partial repaint clipped to a neighboring icon now retain their cached pixels and queue an uncovered-area repaint instead of dimming under the fence backdrop.
- Hardened the Explorer shell channel (Protocol v10) with an anonymous shared-memory section passed over a current-user named pipe, per-attachment random tokens, sender process verification, and safe state-retry and detach guards during active shell calls, commits, and scrolling.
- Fixed double tray menu popups under `NOTIFYICON_VERSION_4`, incomplete timer and message-window teardown during shutdown, unhandled cancellation during shutdown syncs, unhandled staging I/O errors during attachment, partial-failure COM leaks, owner table truncation past 4096 items, secondary-monitor stranger relocation, diagonal resize cursors on top corners, and zero-line mouse-wheel scroll settings.
- Added rounded fence corners, subtle 1 px translucent borders, and a header roll-up chevron, plus full Windows 11 dark mode across Settings, Sorting Rules, and Input dialogs with single-instance window tracking and single-undo rule sorting.
- Added a Manual sort option to the fence menu, configurable OLED fade and hide delays in Settings, a Pause OLED fade toggle in the tray menu, and a Move to monitor submenu on multi-monitor setups; removed the unused Snap to grid checkbox and broken global WPF scrollbar override.

## 0.1.14

- Desktop refresh and icon repositioning now complete the requested composition before returning to partial item paints, clearing icon copies left outside their fences.
- Explorer refresh now schedules viewport recovery even when the shell moves icons internally without the usual position notifications, keeping hidden rows inside scrolled fences.
- Moving a fence repaints Explorer's compositing window along with its icons and keeps the drag preview until the asynchronous replacement frame completes, with a bounded fallback if painting fails.
- Added desktop refresh regression checks for visible and hidden rows, saved scroll positions and fence geometry.

## 0.1.13

- Upgrading from 0.1.11 or earlier removes the separate debug files those versions installed, which named folders of the machine that built them.

## 0.1.12

- A fence sorted by name, type or date modified keeps that choice after a restart. New, renamed and changed items take their sorted place, icons dropped in from another fence keep the fence sorted, and only rearranging icons inside the fence switches it to manual order. The "Sort by" menu shows the current choice.
- Files keep their fence place when an editor saves them through a temporary file or a backup copy, and renaming files quickly, renaming them back or swapping two names no longer throws them out of their fences.
- Matched Apps and Games fences grow only when new items overflow them. They keep the columns the user chose and add only the rows that are needed, and a pair the user keeps small and scrolling is no longer resized.
- Matching the Apps and Games layout moves fences that sit diagonally to each other only once.
- OLED protection keeps the desktop hidden during long periods without input instead of showing it again after about 25 days.
- A file keeps its fence place when a program saves it by deleting the original and renaming a new file to its name.
- When the layout file cannot be read at start, for example because a scanner holds it, Nax-Folders leaves the desktop as it is, accepts no changes and reads the file again every few seconds until it can.
- A failed save is tried again after a short wait, and the times when items were last seen are saved at least twice a day.
- Name patterns with many stars and very large ages in a rule no longer slow down or interrupt the reading of the desktop. The age is limited to a hundred years.
- The Rules window no longer changes the rules in use after "Sort loose icons" without a save.
- A layout saved by a newer version is kept as a copy before this version saves over it, and fences or tabs that share an id after a hand edit get their own ids.
- Redrawing an icon no longer erases a neighbouring icon drawn just before it, and finding an icon's slot no longer scans every icon on the desktop.
- Nax-Folders waits for a monitor when Windows reports none at start or during a display change, instead of failing or saving an empty monitor setup. A second start during that wait opens the settings once the start has finished.
- Release builds no longer contain local folder paths or separate debug files, and the installer build checks this. The uninstaller's clean-up command no longer writes the profile path into its command line.

## 0.1.11

- Fixed OLED protection hiding and repeatedly flashing desktop content after sleep on .NET 11. Idle detection now uses the same Windows uptime clock as the last-input timestamp, including counter rollover and slightly future input timestamps.

## 0.1.10

- Changed desktop icons and labels replace their previous pixels instead of leaving faint copies in the gaps between items. The affected item is cleared within its paint region, preserving neighboring icons and partial repaints without uploading the full desktop.

## 0.1.9

- Apps and Games use a shared default grid when the category fences are created.
- Added "Match Apps and Games layout" to give existing category fences the same columns, rows and frame size, preserving their monitor anchors and saving the previous arrangement.

## 0.1.8

- The Explorer module no longer detaches in the middle of a shell call or a paint that processes other messages. A detach that arrives then waits until the call has returned, which removes two ways Explorer could crash when Nax-Folders exits.
- Pressing Ctrl+A and dragging no longer pulls the hidden rows of scrolled fences out onto the desktop.
- A fence move or scroll that Nax-Folders could not take at once is sent again, and the fence no longer jumps back to its old place.
- The module attaches again after Explorer recreates its desktop list. The warning about a failed attachment appears once instead of every few seconds.
- A module copy cut short by a crash or a full disk is replaced instead of blocking every later start. Uninstalling removes the module copies, and a copy that Explorer still has loaded goes at the next sign-in.
- Nax-Folders warns when Explorer's "Auto arrange icons" is on and stops moving icons while it is.
- Icons brought back from hidden rows take free cells quickly, also on desktops with many icons.
- Fences no longer jump after a drop at display scales above 250 percent.
- Undo after a desktop rename keeps the renamed item in its fence, and items seen since then are not sorted again.
- The drag preview stays directly above the desktop, below application windows.
- Explorer uses less memory while fences are drawn, the shared fence state is never read half-written, and out-of-range values in it are refused.
- A desktop double-click shows hidden icons again even when Nax-Folders does not respond.
- The installer accepts only x64 Windows, and Nax-Folders refuses to start as administrator, where Windows would block Explorer's messages to it.
- Fence titles are never cut in the middle of an emoji, items gone from the desktop for a month are forgotten, and a start without any reported monitor uses the primary one.

## 0.1.7

- Fences fit whole icon cells with equal margins at both monitor edges, and fences that scroll keep a separate gutter for the scrollbar.
- Right-clicking empty space inside a fence opens the fence menu, as the title bar does.

## 0.1.6

- A fence drag finishes only after Explorer has repainted the moved icons, so no icon is left undrawn at the drop position.
- A click on a fence title that does not move the fence no longer repaints the desktop.

## 0.1.5

- Moving a fence stays smooth while Explorer hands desktop painting back and forth, and the preview stays visible until the moved icons are painted.
- Moving a scrolled fence or adapting it to another monitor setup keeps its visible rows and its rolled-up state.

## 0.1.4

- Fence backgrounds are drawn on their own layer, so Explorer paints its icons as usual and icons no longer vanish after a fence moves. The layer lets mouse input through to the desktop.
- The drag preview uses cached icon pixels that keep their original colors, and only icons Explorer actually repainted are captured again.

## 0.1.3

- Fences keep the size you choose and scroll when they hold more icons than fit. The mouse wheel and the scrollbar reach the extra rows, and each scroll position is saved with the monitor layout.
- Icons in rows that are scrolled out of view are parked outside the desktop, so they cannot catch clicks meant for the desktop.
- A drop into a scrolled fence lands at the position the user sees.

## 0.1.2

- Coalesce Explorer repaints and reuse unchanged icon geometry and identities while detecting item replacements. Routine position synchronization uses one native desktop snapshot instead of querying every icon across process boundaries.
- Pace drag previews with precise monitor refresh deadlines and keep the preview visible until the drop is committed.
- Magnetically align moved fences with nearby monitor work-area edges and corners, including the area above the taskbar. Edge alignment survives later icon-grid synchronization.
- Moving overlapping fences keeps their icon memberships separate, avoiding a second correction move of neighboring apps or games.
- Added native regressions for repaint batching, cache invalidation, preview timing and corner snapping, plus an opt-in desktop drag diagnostic that restores icon positions and preserves the saved layout.

## 0.1.1

- Fence dragging follows the pointer smoothly with an icon preview and snaps to the grid on release. Unchanged drag frames reuse cached shell identities.
- Separate apps and games using local shortcut targets and game-launch links. New desktop items can be categorised automatically; existing Programs rules are upgraded, and a layout snapshot is kept before separation.
- OLED mode uses dark fence colors and softer titles, fades fences and desktop icons after one minute of inactivity, and hides them after ninety seconds. Desktop input restores them. Wallpaper and taskbar appearance remain Windows settings.
- Added regression coverage for drag rendering, categorisation, category-rule migration, and OLED fade and restore behavior.

## 0.1.0

- First version: fences with tabs, folder portals, sorting rules, automatic desktop organization, layouts per monitor setup, saved layouts, undo and redo, quick hide, and the Explorer context menu and drag and drop on every item.
- Drawing a selection rectangle on the desktop offers to create a fence there with the selected icons.
- The first start takes over the icon positions Explorer used.
- Explorer's desktop icons come back when the app exits, crashes or is killed, and when it is uninstalled.
