using NaxFolders.Core.Model;

namespace NaxFolders.Native;

internal static class Monitors
{
    private const uint MONITORINFOF_PRIMARY = 1;

    /// <summary>All monitors in physical pixels with their effective scale factor.</summary>
    public static List<MonitorInfo> Enumerate()
    {
        var result = new List<MonitorInfo>();
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref Win32.RECT rect, IntPtr data) =>
        {
            var info = new Win32.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            if (!Win32.GetMonitorInfo(monitor, ref info)) return true;
            double scale = Win32.GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96.0 : 1;
            result.Add(new MonitorInfo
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
            });
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
