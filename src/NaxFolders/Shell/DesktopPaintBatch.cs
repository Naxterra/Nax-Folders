using System.Runtime.InteropServices;
using NaxFolders.Native;

namespace NaxFolders.Shell;

/// <summary>Preserves the last composed frame during a short shell position transaction, then resumes repainting.</summary>
internal sealed class DesktopPaintBatch : IDisposable
{
    private static readonly uint Message = Win32.RegisterWindowMessage(ShellProtocol.PaintBatchMessage);
    private ShellAttachment? _attachment;
    internal static long LastWindow { get; private set; }
    internal static long LastReply { get; private set; }
    internal static int LastError { get; private set; }
    public DesktopPaintBatch(bool positions = false)
    {
        var attachment = ExplorerBridge.ActiveAttachment;
        if (attachment is not null && Send(attachment, positions ? 2 : 1)) _attachment = attachment;
    }
    public void Dispose()
    {
        var attachment = Interlocked.Exchange(ref _attachment, null);
        if (attachment is not null) Send(attachment, 0);
    }
    private static bool Send(ShellAttachment attachment, int operation)
    {
        // Send from the controller's message-pumping thread. A shell STA may be inside Explorer's COM call chain;
        // synchronously sending back from that STA can time out before the list receives the batching request.
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is { HasShutdownStarted: true }) return false;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            try { return dispatcher.Invoke(() => Send(attachment, operation)); }
            catch (OperationCanceledException) { return false; }
        }
        if (ExplorerBridge.ActiveAttachment != attachment) return false;
        IntPtr delivered = ExplorerBridge.Send(attachment, Message, 0, new IntPtr(operation), 250, out IntPtr reply);
        LastWindow = attachment.List.ToInt64(); LastReply = reply.ToInt64(); LastError = delivered == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        return delivered != IntPtr.Zero && reply == new IntPtr(1);
    }
}
