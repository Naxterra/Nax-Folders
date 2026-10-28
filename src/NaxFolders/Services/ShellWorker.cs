using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NaxFolders.Native;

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

/// <summary>Thumbnails and icons by item, size and change time. Results arrive on the UI thread.</summary>
internal sealed class IconCache(ShellWorker worker, Dispatcher ui)
{
    private readonly Dictionary<string, BitmapSource?> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Action<BitmapSource?>>> _pending = new(StringComparer.OrdinalIgnoreCase);

    private static string KeyOf(string id, int pixels, DateTime stamp) => $"{id}|{pixels}|{stamp.Ticks}";

    /// <summary>Calls back with the image, at once when it is cached and later otherwise.</summary>
    public void Request(string id, int pixels, DateTime stamp, Action<BitmapSource?> ready)
    {
        string key = KeyOf(id, pixels, stamp);
        if (_images.TryGetValue(key, out BitmapSource? cached))
        {
            ready(cached);
            return;
        }
        if (_pending.TryGetValue(key, out List<Action<BitmapSource?>>? waiting))
        {
            waiting.Add(ready);
            return;
        }
        _pending[key] = [ready];
        worker.Run(() =>
        {
            try
            {
                return ShellItems.GetImage(id, pixels);
            }
            catch (Exception ex)
            {
                Log.Write($"Icon for {id} failed: {ex.Message}");
                return null;
            }
        }, DispatcherPriority.Background).ContinueWith(task => ui.InvokeAsync(() =>
        {
            BitmapSource? image = task.IsCompletedSuccessfully ? task.Result : null;
            _images[key] = image;
            if (_pending.Remove(key, out List<Action<BitmapSource?>>? callbacks))
            {
                foreach (Action<BitmapSource?> callback in callbacks) callback(image);
            }
        }), TaskScheduler.Default);
    }

    /// <summary>Drops images of one item, for example when the Recycle Bin changes between empty and full.</summary>
    public void Forget(string id)
    {
        foreach (string key in _images.Keys.Where(key => key.StartsWith(id + "|", StringComparison.OrdinalIgnoreCase)).ToList()) _images.Remove(key);
    }

    public void Clear() => _images.Clear();
}
