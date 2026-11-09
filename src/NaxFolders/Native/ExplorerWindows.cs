namespace NaxFolders.Native;

/// <summary>Finds the windows of Explorer's desktop.</summary>
internal static class ExplorerWindows
{
    /// <summary>Explorer's progman window, which owns the desktop.</summary>
    public static IntPtr Progman => Win32.FindWindow("Progman", null);

    public static IntPtr FindDefView()
    {
        IntPtr defView = Win32.FindWindowEx(Progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero) return defView;
        // Before Windows 11 24H2, a wallpaper change can move the view into a top-level WorkerW window.
        IntPtr worker = IntPtr.Zero;
        while ((worker = Win32.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
        {
            defView = Win32.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) return defView;
        }
        return IntPtr.Zero;
    }

    /// <summary>The SysListView32 that shows Explorer's desktop icons, or zero.</summary>
    public static IntPtr FindIconList()
    {
        IntPtr defView = FindDefView();
        return defView == IntPtr.Zero ? IntPtr.Zero : Win32.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
    }
}
