# Must never happen

This list names what Nax-Folders must never do. Every release report marks each item as verified by a named test or as not verified.

1. Nax-Folders never deletes, moves or renames a file on its own. Files change only when the user drops something onto a folder, a program, the Recycle Bin or a folder portal, renames an item, or chooses a shell command such as Delete, and then the Windows shell performs the change. Removing an item from a fence, deleting a tab or a fence, restoring a layout and undoing a change only touch the layout, never a file.
2. Nax-Folders never deletes a file permanently. The Delete key moves items to the Recycle Bin through the shell; only Shift+Delete deletes permanently, and the shell always asks first.
3. Nax-Folders never loses or silently overwrites the user's layout. A damaged layout file is copied under its own dated name before anything else happens, the backup from the previous save is loaded when it is usable, and a layout file that could not be read is never saved over.
4. A crash or power loss never leaves `layout.json` half-written or empty. Every save writes a temporary file first and swaps it in, keeping the previous file as `layout.json.bak`.
5. Explorer's desktop icons never stay hidden after Nax-Folders ends, whether it exits normally, crashes, is killed in Task Manager, the user signs out or Nax-Folders is uninstalled. Nax-Folders hides icons only by skipping them while Explorer draws (rolled-up fences and quick hide) and by parking the icons of rows a fence has scrolled out of view off-screen. Its Explorer module draws every icon again and moves every parked icon back onto a free cell when it detaches, and Nax-Folders never changes the "Show desktop icons" setting.
6. Uninstalling never leaves the autostart entry, the program folder, the copies of the Explorer module or hidden Explorer icons behind. A module copy that Explorer still has loaded is removed at the next sign-in. The user's layouts are deleted only when the user agrees.
7. The fences and the preview shown while a fence is dragged never cover other windows, never take the taskbar's place and never make Windows treat them as a fullscreen app.
8. An item that disappears for a short time, for example while a sync client replaces it, never loses its place in its fence.
9. Nax-Folders never needs or asks for administrator rights.
10. Nax-Folders never sends data about the user's files, desktop or layout off the PC.
