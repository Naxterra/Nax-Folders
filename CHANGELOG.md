# Changelog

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
