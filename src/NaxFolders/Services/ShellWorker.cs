using System.Windows.Threading;

namespace NaxFolders.Services;

/// <summary>
/// A background STA thread for shell calls that may be slow (enumerating folders, making thumbnails), so the desktop
/// never waits for a network drive or a busy thumbnail handler.
/// </summary>
internal sealed class ShellWorker : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Thread _thread;

    public ShellWorker()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "Shell worker",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        _dispatcher = dispatcher!;
    }

    public Task<T> Run<T>(Func<T> work, DispatcherPriority priority = DispatcherPriority.Normal) =>
        _dispatcher.InvokeAsync(work, priority).Task;

    public void Dispose() => _dispatcher.InvokeShutdown();
}
