using System.Runtime.InteropServices;
using NaxFolders.Native;

namespace NaxFolders.Shell;

/// <summary>Preserves the last composed frame during a short shell position transaction, then resumes repainting.</summary>
internal sealed class DesktopPaintBatch : IDisposable
{
    private static readonly uint Message = Win32.RegisterWindowMessage(ShellProtocol.PaintBatchMessage);
    private IntPtr _list;
    internal static long LastWindow { get; private set; }
    internal static long LastReply { get; private set; }
    internal static int LastError { get; private set; }
    public DesktopPaintBatch(bool positions = false)
    {
        IntPtr list = ExplorerWindows.FindIconList();
        _list = list != IntPtr.Zero && Send(list, positions ? 2 : 1) ? list : IntPtr.Zero;
    }
    public void Dispose()
    {
        IntPtr list = Interlocked.Exchange(ref _list, IntPtr.Zero);
        if (list != IntPtr.Zero) Send(list, 0);
    }
    private static bool Send(IntPtr list, int operation)
    {
        // Send from the controller's message-pumping thread. A shell STA may be inside Explorer's COM call chain;
        // synchronously sending back from that STA can time out before the list receives the batching request.
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is { HasShutdownStarted: false } && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => Send(list, operation));
        IntPtr delivered = SendMessageTimeout(list, Message, new IntPtr(Environment.ProcessId), new IntPtr(operation), 2, 250, out IntPtr reply);
        LastWindow = list.ToInt64(); LastReply = reply.ToInt64(); LastError = delivered == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        return delivered != IntPtr.Zero && reply == new IntPtr(1);
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
