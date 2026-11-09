using System.Runtime.InteropServices;
using NaxFolders.Core.Model;

namespace NaxFolders.Native;

internal static class Monitors
{
    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    /// <summary>All monitors in physical pixels with their effective scale factor.</summary>
    public static List<MonitorInfo> Enumerate()
    {
        var result = new List<MonitorInfo>();
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref Win32.RECT rect, IntPtr data) =>
        {
            if (Describe(monitor) is { } info) result.Add(info);
            return true;
        }, IntPtr.Zero);
        // While the session starts or a display driver restarts, the enumeration can come back empty. The primary monitor
        // Windows reports for the origin is used then, so there is always one monitor to place fences on.
        if (result.Count == 0 && Describe(MonitorFromPoint(new Win32.POINT(), MONITOR_DEFAULTTOPRIMARY)) is { } primary)
        {
            primary.Primary = true;
            result.Add(primary);
        }
        return result;
    }

    private static MonitorInfo? Describe(IntPtr monitor)
    {
        var info = new Win32.MONITORINFOEX { cbSize = Marshal.SizeOf<Win32.MONITORINFOEX>() };
        if (monitor == IntPtr.Zero || !Win32.GetMonitorInfo(monitor, ref info)) return null;
        double scale = Win32.GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96.0 : 1;
        return new MonitorInfo
        {
            Left = info.rcMonitor.Left,
            Top = info.rcMonitor.Top,
            Width = info.rcMonitor.Right - info.rcMonitor.Left,
            Height = info.rcMonitor.Bottom - info.rcMonitor.Top,
            WorkLeft = info.rcWork.Left,
            WorkTop = info.rcWork.Top,
            WorkWidth = info.rcWork.Right - info.rcWork.Left,
            WorkHeight = info.rcWork.Bottom - info.rcWork.Top,
            Scale = scale,
            Primary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
        };
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Win32.POINT point, uint flags);
}
