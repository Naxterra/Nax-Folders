# Changelog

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
