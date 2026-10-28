using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NaxFolders.Native;

/// <summary>
/// Hides and shows Explorer's own desktop icons. Only the icon list window is hidden, which Explorer does not remember:
/// after a restart of Explorer or a sign-out the icons are back by themselves, so nothing persists if this app dies.
/// </summary>
internal static class ExplorerDesktop
{
    /// <summary>Explorer's progman window, which owns the desktop.</summary>
    public static IntPtr Progman => Win32.FindWindow("Progman", null);

    /// <summary>Finds the SysListView32 that draws Explorer's desktop icons, or zero.</summary>
    public static IntPtr FindIconList()
    {
        IntPtr defView = FindDefView();
        return defView == IntPtr.Zero ? IntPtr.Zero : Win32.FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
    }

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

    /// <summary>The "Show desktop icons" choice in Explorer's desktop menu.</summary>
    public static bool ExplorerShowsIcons()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return key?.GetValue("HideIcons") is not int value || value == 0;
    }

    /// <summary>Hides Explorer's icons. Returns true when they are hidden now.</summary>
    public static bool HideIcons()
    {
        IntPtr list = FindIconList();
        if (list == IntPtr.Zero) return false;
        if (Win32.IsWindowVisible(list)) Win32.ShowWindow(list, Win32.SW_HIDE);
        return !Win32.IsWindowVisible(list);
    }

    /// <summary>Gives Explorer its icons back, unless the user switched them off in Explorer itself.</summary>
    public static void RestoreIcons()
    {
        IntPtr list = FindIconList();
        if (list != IntPtr.Zero && ExplorerShowsIcons() && !Win32.IsWindowVisible(list)) Win32.ShowWindow(list, Win32.SW_SHOWNA);
    }

    /// <summary>
    /// Reads where Explorer shows each desktop icon now, in screen pixels, so the first start keeps the user's
    /// arrangement. Returns an empty map when Explorer's desktop view cannot be reached. Must run on an STA thread.
    /// </summary>
    public static Dictionary<string, Win32.POINT> ReadIconPositions()
    {
        var result = new Dictionary<string, Win32.POINT>(StringComparer.OrdinalIgnoreCase);
        object? windows = null;
        object? dispatch = null;
        object? view = null;
        IntPtr browserPointer = IntPtr.Zero;
        try
        {
            windows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellNative.CLSID_ShellWindows)!);
            if (windows is not IShellWindows shellWindows) return result;
            object location = 0; // CSIDL_DESKTOP
            object root = null!;
            const int SWC_DESKTOP = 8;
            const int SWFO_NEEDDISPATCH = 1;
            if (shellWindows.FindWindowSW(ref location, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out dispatch) != 0 || dispatch is not IServiceProvider provider) return result;
            Guid service = ShellNative.SID_STopLevelBrowser;
            Guid iid = ShellNative.IID_IShellBrowser;
            if (provider.QueryService(ref service, ref iid, out browserPointer) != 0) return result;
            var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPointer);
            try
            {
                if (browser.QueryActiveShellView(out view) != 0 || view is not IFolderView folderView) return result;
                IntPtr list = FindIconList();
                if (folderView.ItemCount(2 /* SVGIO_ALLVIEW */, out int count) != 0) return result;
                for (int index = 0; index < count; index++)
                {
                    if (folderView.Item(index, out IntPtr pidl) != 0) continue;
                    try
                    {
                        if (folderView.GetItemPosition(pidl, out Win32.POINT point) != 0) continue;
                        if (ShellNative.SHGetNameFromIDList(pidl, ShellNative.SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr name) != 0) continue;
                        string? id = ShellNative.TakeString(name);
                        if (string.IsNullOrEmpty(id)) continue;
                        if (list != IntPtr.Zero) Win32.ClientToScreen(list, ref point);
                        result[id] = point;
                    }
                    finally
                    {
                        ShellNative.ILFree(pidl);
                    }
                }
            }
            finally
            {
                ShellNative.Release(browser);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Services.Log.Write("Reading Explorer's icon positions failed: " + ex.Message);
        }
        finally
        {
            if (browserPointer != IntPtr.Zero) Marshal.Release(browserPointer);
            ShellNative.Release(view);
            ShellNative.Release(dispatch);
            ShellNative.Release(windows);
        }
        return result;
    }
}
