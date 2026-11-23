using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;
using NaxFolders.Native;
using NaxFolders.Services;
using NaxFolders.Shell;
using NaxFolders.Views;

namespace NaxFolders;

/// <summary>
/// Owns the layout and keeps Explorer's desktop in step with it: publishes the fences to the Explorer module, puts the
/// real icons into their fences, follows icons the user drags in or out, and answers the module's clicks with menus.
/// Everything here runs on the UI thread; calls into Explorer's view run on the <see cref="ShellWorker"/>.
/// </summary>
internal sealed class DesktopController
{
    private const int SpiSetWorkArea = 0x002F;
    private const double HeaderDip = 32;
    private const double FontDip = 15;
    private const double PaddingDip = 6;

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly LayoutStore _store;
    private readonly bool _diagnostic;
    internal event Action<ShellEvent, IReadOnlyList<(int X, int Y)>>? DiagnosticEvent;
    internal IntPtr DiagnosticMenuOwner { get; set; }
    internal bool DiagnosticReady => _snapshot is not null && !_syncing && _bridge is { IsAttached: true };
    internal double DiagnosticMaxReadMs { get; private set; }
    internal double DiagnosticMaxMoveMs { get; private set; }
    internal string DiagnosticReadTrace => _icons.ReadTrace;
    /// <summary>The published positions of the Apps and Games fences, for the self-test that compares their layout.</summary>
    internal IReadOnlyList<int> DiagnosticCategoryIndexes => _published.Select((id, index) => (id, index))
        .Where(entry => _layout.Fences.FirstOrDefault(fence => fence.Id == entry.id)?.AutoCategory is ItemCategory.Apps or ItemCategory.Games)
        .Select(entry => entry.index).ToList();
    private readonly UndoHistory _history = new();
    private readonly ShellWorker _worker = new();
    private readonly DesktopIcons _icons = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly List<DateTime> _explorerRestarts = [];
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _displayTimer;
    private readonly DispatcherTimer _watchdog;
    private readonly DispatcherTimer _periodicSync;
    private readonly DispatcherTimer _appearanceTimer;
    private int _presentationOpacity = 255;
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");

    private DesktopLayout _layout = new();
    private List<MonitorInfo> _monitors = [];
    private string _setupKey = "";
    private HwndSource? _messageWindow;
    private TrayIcon? _tray;
    private ExplorerBridge? _bridge;
    internal ExplorerBridge DiagnosticBridge => _bridge ?? throw new InvalidOperationException("The desktop bridge is unavailable.");
    private SettingsWindow? _settingsWindow;
    private RulesWindow? _rulesWindow;
    private bool _oledFadePaused;
    private IntPtr _progman;
    private DesktopSnapshot? _snapshot;
    private DesktopSnapshot? _nativeSnapshot;
    private TaskCompletionSource<DesktopSnapshot?>? _snapshotRequest;
    private int _snapshotRequestNumber;
    private List<Guid> _published = [];
    private readonly Dictionary<uint, List<Guid>> _publishedBySequence = [];
    /// <summary>
    /// Desktop renames of this session in order, numbered from one. Each undo state carries the count of renames made
    /// before it was taken, and a restored state gets exactly the renames made after that.
    /// </summary>
    private readonly List<(long Number, string OldId, string NewId, bool ReplacesExisting)> _renames = [];
    private readonly DesktopNames _names = new();
    private long _renameCount;
    private bool _autoArrangeShown;
    private readonly DateTime _startedAt = DateTime.Now;
    private static readonly TimeSpan ForgetSettleTime = TimeSpan.FromHours(1);
    private int _attachFailures;
    private const int MaxAttachFailures = 6;
    private bool _hiddenAll;
    private bool _syncing;
    private bool _dragActive;
    private DateTime _dragStartedAt;
    private int _dragGeneration;
    private int _activeDragNumber;
    private int _lastEndedDragNumber;
    private int _moduleInstance;
    private Guid? _hoverExpandedFence;
    private readonly HashSet<Guid> _revealedDuringDrag = [];

    // True after a drag whose dragged icons are not known (both lists lost, or a list cut short): every icon that moved
    // since the previous reading then counts as dragged, so the drop is not undone.
    private bool _dragUnknown;
    private HashSet<string> _draggedAtStart = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _draggedPending = new(StringComparer.OrdinalIgnoreCase);

    // Where the dragged icons are after the drop; matched against the next reading, which already shows them there.
    private readonly List<(int X, int Y)> _droppedPositions = [];
    private ShellGrid? _publishedGrid;
    private bool _syncAgain;
    private bool _matchCategoryLayoutsPending;
    private bool _saveFailedShown;
    /// <summary>
    /// The layout file could not be read at start (for example, a scanner held it). Until a retry reads it, nothing on the
    /// desktop is changed and no edit is accepted, so neither the desktop nor the file can lose the user's arrangement.
    /// </summary>
    private bool _layoutUnavailable;
    /// <summary>
    /// False until the start has read the layout file. Before that, the layout in memory is an empty placeholder, and
    /// saving it would replace the user's layout, so nothing is saved and no change is accepted.
    /// </summary>
    private bool _layoutLoaded;
    private bool _showWhenLoaded;
    private int _startAttempts;
    private readonly DispatcherTimer _reloadTimer;
    private readonly List<(string OldId, string NewId, bool ReplacesExisting)> _renamesWhileUnavailable = [];
    private DateTime _lastSaved = DateTime.Now;
    private int _saveFailures;
    private bool _shuttingDown;
    private bool _attachBlocked;
    private DateTime _lastAttachAttempt;

    private Arrangement Current => _layout.Arrangements[_setupKey];
    private MonitorInfo Primary => MonitorSetup.PrimaryOf(_monitors);

    public DesktopController(LayoutStore? store = null, bool diagnostic = false)
    {
        _store = store ?? new LayoutStore(Path.Combine(Log.DataFolder, "layout.json"));
        _diagnostic = diagnostic;
        _appearanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _appearanceTimer.Tick += (_, _) => UpdatePresentation();
        _saveTimer = Timer(700, Save);
        _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _reloadTimer.Tick += (_, _) => TryReloadLayout();
        _syncTimer = Timer(150, Sync);
        _displayTimer = Timer(800, OnDisplayChanged);
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdog.Tick += (_, _) => Watchdog();
        // Explorer does not report every icon move (for example "Sort by" from its own menu), so the desktop is also read
        // now and then. Each reading runs on Explorer's desktop thread, so it stays rare.
        _periodicSync = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _periodicSync.Tick += (_, _) => Sync();
    }

    private DispatcherTimer Timer(int milliseconds, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        return timer;
    }

    private static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    private static string ModulePath => Path.Combine(AppContext.BaseDirectory, "NaxFolders.Shell.dll");

    // ---------------------------------------------------------------- start and stop

    public void Start()
    {
        // Early in a session or while a display driver restarts, Windows can report no monitor at all. Starting then would
        // fail or record an empty monitor setup, so the start waits for a monitor, for two minutes at most.
        List<MonitorInfo> monitors = Monitors.Enumerate();
        if (monitors.Count == 0)
        {
            if (_startAttempts++ == 0) Log.Write("No monitor is reported yet; the start waits for one.");
            if (_startAttempts > 60)
            {
                Log.Write("Start failed: no monitor was reported for two minutes.");
                Application.Current.Shutdown(1);
                return;
            }
            var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            wait.Tick += (_, _) => { wait.Stop(); Start(); };
            wait.Start();
            return;
        }
        try
        {
            Log.Write($"Start {typeof(DesktopController).Assembly.GetName().Version}.");
            LoadResult load = _store.Load();
            _layout = load.Layout;
            _layoutLoaded = true;
            Log.Write($"Layout {load.Status}: {_layout.Fences.Count} fences, {_layout.Rules.Count} rules.");
            _monitors = monitors;
            EnsureArrangement();
            CreateMessageWindow();
            _tray = new TrayIcon(_messageWindow!.Handle, Loc.AppName);
            ReportLoad(load);
            if (load.Status == LoadStatus.Unreadable)
            {
                _layoutUnavailable = true;
                _reloadTimer.Start();
            }
            // A layout taken from a newer version, a backup or a repair is written back at once, so the next start finds
            // it as it is now and does not keep another copy or warn again.
            if (load.Status is LoadStatus.FromNewerVersion or LoadStatus.RestoredFromBackup or LoadStatus.Damaged) ScheduleSave();

            _bridge = new ExplorerBridge(_ui, _messageWindow.Handle);
            _bridge.EventReceived += OnShellEvent;
            _bridge.AttachFailed += reason =>
            {
                Log.Write("Attaching to Explorer failed: " + reason);
                // One warning per run of failures. The watchdog tries a few more times, then waits for an Explorer restart.
                if (_attachFailures++ == 0) _tray?.ShowBalloon(Loc.ProblemTitle, Loc.AttachFailed, warning: true);
            };
            _progman = ExplorerWindows.Progman;
            if (!File.Exists(ModulePath)) throw new FileNotFoundException("The Explorer module is missing.", ModulePath);
            Publish();
            AttachModule();
            StartWatchers();
            _watchdog.Start();
            _periodicSync.Start();
            _appearanceTimer.Start();
            if (load.Status == LoadStatus.New) _tray.ShowBalloon(Loc.WelcomeTitle, Loc.WelcomeText);
            if (_showWhenLoaded) { _showWhenLoaded = false; ShowFromSecondStart(); }
        }
        catch (Exception ex)
        {
            Log.Write("Start failed: " + ex);
            Shutdown();
            Application.Current.Shutdown(1);
        }
    }

    private void AttachModule()
    {
        if (_bridge is null || _attachBlocked) return;
        _lastAttachAttempt = DateTime.Now;
        _bridge.Attach(ModulePath);
    }

    private void ReportLoad(LoadResult load)
    {
        switch (load.Status)
        {
            case LoadStatus.Unreadable:
                Log.Write("Layout unreadable: " + load.Error);
                _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutUnreadable, warning: true);
                break;
            case LoadStatus.RestoredFromBackup when load.DamagedCopyPath is not null:
                Log.Write($"Layout damaged ({load.Error}); backup loaded, copy at {load.DamagedCopyPath}.");
                _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutRestored(Path.GetFileName(load.DamagedCopyPath)), warning: true);
                break;
            case LoadStatus.FromNewerVersion:
                Log.Write($"Layout written by a newer version; a copy was kept at {load.DamagedCopyPath}.");
                _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutFromNewerVersion(Path.GetFileName(load.DamagedCopyPath ?? "")), warning: true);
                break;
            case LoadStatus.Damaged:
                Log.Write($"Layout damaged ({load.Error}); copy at {load.DamagedCopyPath}.");
                _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutDamaged(Path.GetFileName(load.DamagedCopyPath ?? "")), warning: true);
                break;
        }
    }

    /// <summary>Reads the layout file again while it was unreadable, and takes it up once it can be read.</summary>
    private void TryReloadLayout()
    {
        if (!_layoutUnavailable || _shuttingDown) { _reloadTimer.Stop(); return; }
        LoadResult load;
        try { load = _store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("Reading the layout again failed: " + ex.Message); return; }
        if (load.Status == LoadStatus.Unreadable) return;
        _reloadTimer.Stop();
        _layoutUnavailable = false;
        _layout = load.Layout;
        // Renames during the outage are applied to the layout that could finally be read.
        bool renamed = _renamesWhileUnavailable.Count > 0;
        foreach (var (oldId, newId, replacesExisting) in _renamesWhileUnavailable) LayoutEditor.RenameItem(_layout, oldId, newId, replacesExisting);
        _renamesWhileUnavailable.Clear();
        Log.Write($"Layout {load.Status} on a later attempt: {_layout.Fences.Count} fences, {_layout.Rules.Count} rules.");
        if (load.Status != LoadStatus.Loaded && load.Status != LoadStatus.New) ReportLoad(load);
        _dragGeneration++;
        EnsureArrangement();
        EnsureFencePlacements();
        if (renamed || load.Status != LoadStatus.Loaded) ScheduleSave();
        Publish();
        Restart(_syncTimer);
    }

    public void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _reloadTimer.Stop();
        _watchdog.Stop();
        _periodicSync.Stop();
        _appearanceTimer.Stop();
        _syncTimer.Stop();
        _displayTimer.Stop();
        _saveTimer.Stop();
        Save();
        _settingsWindow?.Close();
        _rulesWindow?.Close();
        foreach (FileSystemWatcher watcher in _watchers) watcher.Dispose();
        // The module shows every icon again and stops drawing; it would also do that by itself once this process ends.
        _bridge?.Dispose();
        _tray?.Dispose();
        _messageWindow?.Dispose();
        _messageWindow = null;
        _worker.Dispose();
        Log.Write("Stopped; the Explorer module was told to detach.");
    }

    public void Exit()
    {
        Shutdown();
        Application.Current.Shutdown();
    }

    /// <summary>A second start of the app shows hidden icons and opens the settings.</summary>
    public void ShowFromSecondStart()
    {
        // While the start still waits for a monitor, the request is kept and carried out once the layout is loaded.
        if (!_layoutLoaded)
        {
            if (!_showWhenLoaded) Log.Write("A second start arrived before the layout was loaded; it is carried out after the start.");
            _showWhenLoaded = true;
            return;
        }
        if (_hiddenAll) ToggleHideAll();
        ShowSettings();
    }

    // ---------------------------------------------------------------- messages from Windows and the module

    private void CreateMessageWindow()
    {
        var parameters = new HwndSourceParameters("Nax-Folders messages")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, never shown
            ExtendedWindowStyle = Win32.WS_EX_TOOLWINDOW,
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(MessageHook);
    }

    private IntPtr MessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_bridge?.TryHandleMessage(message, wParam, lParam) == true)
        {
            handled = true;
            return new IntPtr(1);
        }
        if (message == TrayIcon.CallbackMessage)
        {
            // Under NOTIFYICON_VERSION_4 Windows sends WM_RBUTTONUP + WM_CONTEXTMENU and WM_LBUTTONUP + NIN_SELECT.
            // Listening only to the version-4 semantic events prevents a second tray menu from opening immediately.
            int trayEvent = TrayIcon.EventOf(lParam);
            if (!_shuttingDown && trayEvent is Win32.WM_CONTEXTMENU or 0x400 /* NIN_SELECT */ or 0x401 /* NIN_KEYSELECT */)
                _ui.BeginInvoke(ShowTrayMenu);
            handled = true;
            return IntPtr.Zero;
        }
        if (message == (int)_taskbarCreated)
            _ui.BeginInvoke(() =>
            {
                if (_shuttingDown) return;
                if (_progman == ExplorerWindows.Progman) _tray?.Add();
                else OnExplorerRestarted();
            });
        else if (!_shuttingDown && (message == Win32.WM_DISPLAYCHANGE || (message == Win32.WM_SETTINGCHANGE && (int)wParam == SpiSetWorkArea))) Restart(_displayTimer);
        return IntPtr.Zero;
    }

    private void OnShellEvent(ShellEvent e, IReadOnlyList<(int X, int Y)> points)
    {
        if (_shuttingDown) return;
        if (_diagnostic) DiagnosticEvent?.Invoke(e, points);
        // Fence moves and scrolls carry the sequence of the publication their index refers to; they can arrive late.
        Fence? fence = e.Kind is ShellEventKind.FenceRectChanged or ShellEventKind.ScrollChanged
            ? PublishedFence(e.Fence, (uint)e.ScreenX)
            : PublishedFence(e.Fence, 0);
        var rect = new PixelRect(e.Left, e.Top, e.Right, e.Bottom);
        // A report the module had to send again may arrive twice; ScreenY numbers it, and each number is taken once.
        if (e.Kind is ShellEventKind.FenceRectChanged or ShellEventKind.ScrollChanged && e.ScreenY != 0 && !TakeNotice(e.ScreenY)) return;
        switch (e.Kind)
        {
            case ShellEventKind.PositionsSnapshot when e.ScreenY == _moduleInstance:
                if (e.Fence != -1 && (_snapshotRequest is null || e.Fence != _snapshotRequestNumber)) break;
                _nativeSnapshot = _dragActive ? null : MatchNativeSnapshot(e, points);
                if (e.Fence != -1) _snapshotRequest?.TrySetResult(_nativeSnapshot);
                break;
            case ShellEventKind.Attached:
                Log.Write("The Explorer module attached.");
                // A new attachment counts its drags from one again; messages of earlier ones carry another instance.
                ResetDrag();
                _attachFailures = 0;
                // A module in a new Explorer numbers its reports from one again, possibly before the taskbar message
                // arrives. Within one Explorer the numbers keep rising, so clearing on every attachment is safe.
                _takenNotices.Clear(); _takenOrder.Clear();
                _moduleInstance = e.Top;
                _hoverExpandedFence = null;
                Restart(_syncTimer);
                break;
            case ShellEventKind.Detached:
                Log.Write("The Explorer module detached.");
                ResetDrag();
                _moduleInstance = 0;
                _hoverExpandedFence = null;
                break;
            case ShellEventKind.HoverExpansion when e.Top == _moduleInstance:
                _hoverExpandedFence = fence?.Id;
                if (_dragActive && fence is not null) _revealedDuringDrag.Add(fence.Id);
                break;
            case ShellEventKind.PositionsChanged:
                Restart(_syncTimer);
                break;
            case ShellEventKind.DesktopActivity:
                UpdatePresentation(wake: true);
                break;
            case ShellEventKind.DragStarted:
                _nativeSnapshot = null;
                // Readings are held back until the drag is over. Messages of an earlier attachment, and late messages
                // about a drag that already ended, are ignored.
                if (e.Top != _moduleInstance || e.Left <= _lastEndedDragNumber) break;
                if (!_dragActive || e.Left != _activeDragNumber)
                {
                    _dragActive = true;
                    _activeDragNumber = e.Left;
                    _dragStartedAt = DateTime.Now;
                    _dragGeneration++;
                    _draggedAtStart.Clear();
                    if (_hoverExpandedFence is { } revealed) _revealedDuringDrag.Add(revealed);
                }
                if (_snapshot is not null) _draggedAtStart.UnionWith(IdsAt(_snapshot, points));
                if (e.Fence == 1) _dragUnknown = true;
                break;
            case ShellEventKind.IconsDragged:
                if (e.Top == _moduleInstance) EndDrag(e.Left, points, listCut: e.Fence == 1);
                break;
            case ShellEventKind.FenceRectChanged when fence is not null:
                _dragGeneration++;
                MoveFence(fence, rect);
                break;
            case ShellEventKind.ScrollChanged when fence is not null && e.Top == _moduleInstance:
                _dragGeneration++;
                if (Current.Fences.TryGetValue(fence.Id, out FencePlacement? scrolled)) scrolled.ScrollRow = Math.Clamp(e.Left, 0, 4095);
                Publish();
                ScheduleSave();
                Restart(_syncTimer);
                break;
            case ShellEventKind.HeaderDoubleClick when fence is not null:
                ToggleRoll(fence);
                break;
            case ShellEventKind.HeaderMenu when fence is not null:
                ShowFenceMenu(fence, e.ScreenX, e.ScreenY);
                break;
            case ShellEventKind.DesktopDoubleClick:
                if (_layout.Settings.QuickHideOnDoubleClick || _hiddenAll) ToggleHideAll();
                break;
            case ShellEventKind.RectangleDrawn:
                OfferFenceForRectangle(rect, e.ScreenX, e.ScreenY);
                break;
        }
    }

    private readonly HashSet<int> _takenNotices = [];
    private readonly Queue<int> _takenOrder = new();

    private bool TakeNotice(int serial)
    {
        if (!_takenNotices.Add(serial)) return false;
        _takenOrder.Enqueue(serial);
        if (_takenOrder.Count > 256) _takenNotices.Remove(_takenOrder.Dequeue());
        return true;
    }

    private void OnExplorerRestarted()
    {
        IntPtr progman = ExplorerWindows.Progman;
        if (_shuttingDown || progman == IntPtr.Zero || progman == _progman) return;
        Log.Write("Explorer restarted.");
        _tray?.Add();
        _progman = progman;
        _attachFailures = 0;
        // A new Explorer numbers its reports from one again.
        _takenNotices.Clear(); _takenOrder.Clear();
        _bridge?.Reset();
        _nativeSnapshot = null;
        _worker.Run(() =>
        {
            _icons.Reset();
            return true;
        });
        // Explorer restarting right after the module attached may mean the module crashed it: stop after two such restarts.
        _explorerRestarts.Add(DateTime.Now);
        _explorerRestarts.RemoveAll(time => DateTime.Now - time > TimeSpan.FromMinutes(3));
        if (_explorerRestarts.Count >= 2 && DateTime.Now - _lastAttachAttempt < TimeSpan.FromMinutes(3))
        {
            _attachBlocked = true;
            Log.Write("Explorer restarted twice shortly after the module attached; the module stays off until Nax-Folders restarts.");
            _tray?.ShowBalloon(Loc.ProblemTitle, Loc.ModuleBlocked, warning: true);
            return;
        }
        Publish();
        AttachModule();
    }

    private void Watchdog()
    {
        // If no end of a drag arrives within two minutes (Explorer restarted in the middle of one), readings resume. The
        // drag's number is not marked as ended, so a late end of it is still taken and its icons may change fences.
        if (_dragActive && DateTime.Now - _dragStartedAt > TimeSpan.FromMinutes(2))
        {
            Log.Write("No end of the icon drag was reported within two minutes; readings resume.");
            _dragActive = false;
            _dragGeneration++;
            Restart(_syncTimer);
        }
        IntPtr progman = ExplorerWindows.Progman;
        if (progman != IntPtr.Zero && progman != _progman)
        {
            OnExplorerRestarted();
            return;
        }
        if (_bridge is { IsAttached: false } && !_attachBlocked && _attachFailures < MaxAttachFailures && DateTime.Now - _lastAttachAttempt > TimeSpan.FromSeconds(10)) AttachModule();
    }

    private void OnDisplayChanged()
    {
        if (_shuttingDown || !_layoutLoaded) return;
        _nativeSnapshot = null;
        // While a display driver restarts, no monitor may be reported. The monitors known so far stay, and the change is
        // looked at again shortly, so no empty monitor setup is ever taken or saved.
        List<MonitorInfo> monitors = Monitors.Enumerate();
        if (monitors.Count == 0) { Restart(_displayTimer); return; }
        _monitors = monitors;
        EnsureArrangement();
        Publish();
        Restart(_syncTimer);
        ScheduleSave();
    }

    private void StartWatchers()
    {
        foreach (string folder in DesktopFolders())
        {
            try
            {
                var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                watcher.Created += (_, e) => _ui.BeginInvoke(() => { _names.Created(e.FullPath, DateTime.UtcNow); _nativeSnapshot = null; Restart(_syncTimer); });
                watcher.Deleted += (_, e) => _ui.BeginInvoke(() =>
                {
                    // A save through a backup copy moved the original's place to the backup name; it goes back.
                    if (_names.Deleted(e.FullPath, DateTime.UtcNow) is { } restore && LayoutEditor.HasPlace(_layout, restore.OldId))
                        ApplyRename(restore.OldId, restore.NewId, false);
                    _nativeSnapshot = null;
                    Restart(_syncTimer);
                });
                watcher.Renamed += (_, e) => _ui.BeginInvoke(() =>
                {
                    _nativeSnapshot = null;
                    // A rename onto a name that exists replaced that file, as an editor's safe save does, and the file
                    // keeps its place. While the folders are being listed the names are not known, and an entry the
                    // layout keeps under the new name is then kept rather than lost.
                    bool replacesExisting = _names.Renamed(e.OldFullPath, e.FullPath, DateTime.UtcNow) ?? LayoutEditor.HasPlace(_layout, e.FullPath);
                    ApplyRename(e.OldFullPath, e.FullPath, replacesExisting);
                    Restart(_syncTimer);
                });
                // Lost events leave the list of names wrong, so it is read again.
                watcher.Error += (_, _) => _ui.BeginInvoke(ListDesktopNames);
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write($"Watching {folder} failed: {ex.Message}");
            }
        }
        ListDesktopNames();
    }

    private static IEnumerable<string> DesktopFolders() =>
        new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
            .Where(folder => folder.Length > 0 && Directory.Exists(folder)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Lists the desktop folders on a worker thread, because a redirected or cloud desktop can take long to list. Events
    /// that arrive meanwhile are recorded and applied to the result on this thread.
    /// </summary>
    private void ListDesktopNames()
    {
        long listing = _names.BeginListing();
        Task.Run(() =>
        {
            var names = new List<string>();
            foreach (string folder in DesktopFolders())
            {
                try { names.AddRange(Directory.EnumerateFileSystemEntries(folder)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Listing {folder} failed: {ex.Message}"); }
            }
            _ui.BeginInvoke(() => _names.CompleteListing(listing, names));
        });
    }

    private void ApplyRename(string oldId, string newId, bool replacesExisting)
    {
        if (_layoutUnavailable)
        {
            _renamesWhileUnavailable.Add((oldId, newId, replacesExisting));
            return;
        }
        LayoutEditor.RenameItem(_layout, oldId, newId, replacesExisting);
        _renames.Add((++_renameCount, oldId, newId, replacesExisting));
        TrimRenames();
        ScheduleSave();
    }

    // ---------------------------------------------------------------- layout state

    private void EnsureArrangement()
    {
        _setupKey = MonitorSetup.KeyOf(_monitors);
        if (!_layout.Arrangements.TryGetValue(_setupKey, out Arrangement? arrangement))
        {
            Arrangement? source = _layout.Arrangements.GetValueOrDefault(_layout.LastSetup) ?? _layout.Arrangements.Values.LastOrDefault();
            arrangement = source is null ? new Arrangement() : MonitorSetup.Adapt(source, _monitors);
            _layout.Arrangements[_setupKey] = arrangement;
        }
        arrangement.Monitors = _monitors.Select(monitor => LayoutJson.Clone(monitor)).ToList();
        _layout.LastSetup = _setupKey;
        EnsureFencePlacements();
    }

    private void EnsureFencePlacements()
    {
        foreach (Fence fence in _layout.Fences)
        {
            Current.Fences[fence.Id] = Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)
                ? MonitorSetup.ClampFence(placement, MonitorSetup.Resolve(_monitors, placement.Monitor))
                : NewFencePlacement(Primary, 330, 230);
        }
        foreach (Guid stale in Current.Fences.Keys.Where(id => LayoutEditor.FindFence(_layout, id) is null).ToList()) Current.Fences.Remove(stale);
    }

    private FencePlacement NewFencePlacement(MonitorInfo monitor, double width, double height)
    {
        var taken = Current.Fences.Values
            .Where(placement => MonitorSetup.Resolve(_monitors, placement.Monitor).Key == monitor.Key)
            .Select(placement => new RectD(placement.X, placement.Y, placement.Width, placement.Height))
            .ToList();
        RectD spot = Snapping.FindFreeFenceSpot(monitor.WorkAreaDip, width, height, taken, margin: 20);
        return new FencePlacement { Monitor = monitor.Key, X = spot.X, Y = spot.Y, Width = spot.Width, Height = spot.Height };
    }

    /// <summary>Records the state for undo, applies a change, then saves, republishes and lines the icons up again.</summary>
    private void Change(Action mutate, bool undoable = true)
    {
        if (!_layoutLoaded) return;
        if (_layoutUnavailable)
        {
            // The change could not be saved and would be lost when the real layout is read.
            _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutUnreadable, warning: true);
            return;
        }
        _dragGeneration++;
        if (undoable) RecordUndo();
        mutate();
        EnsureFencePlacements();
        ScheduleSave();
        Publish();
        Restart(_syncTimer);
    }

    public void Undo()
    {
        string? state = _history.Undo(LayoutJson.Serialize(_layout), _renameCount);
        if (state is not null) ReplaceLayout(state, _history.LastMark);
    }

    public void Redo()
    {
        string? state = _history.Redo(LayoutJson.Serialize(_layout), _renameCount);
        if (state is not null) ReplaceLayout(state, _history.LastMark);
    }

    private void RecordUndo()
    {
        _history.Record(LayoutJson.Serialize(_layout), _renameCount);
        TrimRenames();
    }

    /// <summary>Renames older than every state undo or redo can still return are in all of them already.</summary>
    private void TrimRenames()
    {
        long oldest = _history.OldestMark ?? _renameCount;
        _renames.RemoveAll(rename => rename.Number <= oldest);
    }

    private void ReplaceLayout(string state, long renamesBefore)
    {
        // A move computed for the layout before the undo must not be applied to the restored one.
        _dragGeneration++;
        Dictionary<string, DateTime> known = _layout.KnownItems;
        _layout = LayoutJson.Deserialize(state);
        LayoutEditor.KeepIdentities(_layout, known, _renames.Where(rename => rename.Number > renamesBefore).Select(rename => (rename.OldId, rename.NewId, rename.ReplacesExisting)), DateTime.Now);
        TrimRenames();
        EnsureArrangement();
        ScheduleSave();
        Publish();
        Restart(_syncTimer);
    }

    private void ScheduleSave() => Restart(_saveTimer);

    private void Save()
    {
        if (!_layoutLoaded) return;
        try
        {
            if (_store.Save(_layout))
            {
                _saveFailedShown = false;
                _saveFailures = 0;
                _saveTimer.Interval = TimeSpan.FromMilliseconds(700);
                _lastSaved = DateTime.Now;
            }
            else
            {
                Log.Write("Saving the layout was refused, because the layout file could not be read.");
                if (!_saveFailedShown) _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutUnreadable, warning: true);
                _saveFailedShown = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Write("Saving the layout failed: " + ex.Message);
            if (!_saveFailedShown) _tray?.ShowBalloon(Loc.ProblemTitle, Loc.SaveFailed, warning: true);
            _saveFailedShown = true;
            // A file held for a moment (a scanner, a backup) is tried again soon, waiting longer after each failure.
            if (!_shuttingDown)
            {
                _saveFailures++;
                _saveTimer.Interval = TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(5, _saveFailures - 1)));
                _saveTimer.Start();
            }
        }
    }

    // ---------------------------------------------------------------- geometry between the layout and Explorer's view

    /// <summary>The screen position of the icon view's client origin; icon positions are relative to it.</summary>
    private static (int X, int Y) ViewOrigin()
    {
        var point = new Win32.POINT();
        IntPtr list = ExplorerWindows.FindIconList();
        if (list != IntPtr.Zero) Win32.ClientToScreen(list, ref point);
        return (point.X, point.Y);
    }

    private PixelRect ToPixels(FencePlacement placement)
    {
        MonitorInfo monitor = MonitorSetup.Resolve(_monitors, placement.Monitor);
        var (originX, originY) = ViewOrigin();
        int left = (int)Math.Round(monitor.Left + placement.X * monitor.Scale) - originX;
        int top = (int)Math.Round(monitor.Top + placement.Y * monitor.Scale) - originY;
        return new PixelRect(left, top, left + (int)Math.Round(placement.Width * monitor.Scale), top + (int)Math.Round(placement.Height * monitor.Scale));
    }

    private FencePlacement FromPixels(PixelRect rect, bool rolledUp)
    {
        var (originX, originY) = ViewOrigin();
        int centerX = (rect.Left + rect.Right) / 2 + originX, centerY = rect.Top + originY + 10;
        MonitorInfo monitor = _monitors.FirstOrDefault(m => centerX >= m.Left && centerX < m.Left + m.Width && centerY >= m.Top && centerY < m.Top + m.Height) ?? Primary;
        var placement = new FencePlacement
        {
            Monitor = monitor.Key,
            X = (rect.Left + originX - monitor.Left) / monitor.Scale,
            Y = (rect.Top + originY - monitor.Top) / monitor.Scale,
            Width = rect.Width / monitor.Scale,
            Height = rect.Height / monitor.Scale,
            RolledUp = rolledUp,
        };
        return MonitorSetup.ClampFence(placement, monitor);
    }

    private FenceGrid Grid(DesktopSnapshot snapshot)
    {
        // Explorer's grid origin is read only while Explorer aligns icons to it; then every icon lies on it.
        (int X, int Y)? origin = snapshot.AlignToGrid ? FenceGrid.OriginOf(snapshot.Positions.Values.Where(point => !FenceViewport.IsParked(point)), snapshot.CellWidth, snapshot.CellHeight) : null;
        return new(HeaderPixels, snapshot.CellWidth, snapshot.CellHeight, (int)Math.Round(PaddingDip * Primary.Scale), origin, snapshot.AnchorInset);
    }

    /// <summary>The work area of the monitor a fence is on, in the icon view's pixels.</summary>
    private PixelRect WorkAreaPixels(PixelRect fence)
    {
        var (originX, originY) = ViewOrigin();
        int centerX = (fence.Left + fence.Right) / 2 + originX, centerY = fence.Top + originY + 10;
        MonitorInfo monitor = _monitors.FirstOrDefault(m => centerX >= m.Left && centerX < m.Left + m.Width && centerY >= m.Top && centerY < m.Top + m.Height) ?? Primary;
        return new PixelRect(monitor.WorkLeft - originX, monitor.WorkTop - originY, monitor.WorkLeft + monitor.WorkWidth - originX, monitor.WorkTop + monitor.WorkHeight - originY);
    }

    /// <summary>Snaps a fence rectangle to Explorer's icon grid inside its work area, once the grid is known.</summary>
    private PixelRect SnapToGrid(PixelRect rect) => _snapshot is { } snapshot ? Grid(snapshot).Snap(rect, WorkAreaPixels(rect)) : rect;

    private static Dictionary<string, DesktopItem> ItemsById(DesktopSnapshot snapshot) =>
        snapshot.Items.DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);

    private static FenceTab ItemsTab(Fence fence) =>
        fence.CurrentTab.Kind == TabKind.Items ? fence.CurrentTab : fence.Tabs.FirstOrDefault(tab => tab.Kind == TabKind.Items) ?? fence.CurrentTab;

    /// <summary>Writes the fences for the module in its pixel coordinates.</summary>
    private void Publish()
    {
        if (_bridge is null || _shuttingDown) return;
        var fences = new List<SharedFence>();
        var owners = new List<SharedOwner>();
        var present = _snapshot?.Positions.Keys.ToDictionary(id => id, id => id, StringComparer.OrdinalIgnoreCase);
        var ownedKeys = new HashSet<ulong>();
        _published = [];
        foreach (Fence fence in _layout.Fences.Take(ShellProtocol.MaxFences))
        {
            if (!Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) continue;
            PixelRect rect = ToPixels(placement);
            List<string> members = ItemsTab(fence).Items.Where(id => present?.ContainsKey(id) == true).ToList();
            FenceViewport? viewport = _snapshot is { } snapshot ? FenceViewport.Create(Grid(snapshot), rect, members.Count, placement.ScrollRow) : null;
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fence.Color);
            if (_layout.Settings.OledMode) color = System.Windows.Media.Color.FromRgb((byte)Math.Min(32, (int)color.R), (byte)Math.Min(32, (int)color.G), (byte)Math.Min(32, (int)color.B));
            bool light = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.6;
            uint alpha = (uint)Math.Round(Math.Clamp(fence.Opacity, 0.1, 1) * 255);
            fences.Add(new SharedFence
            {
                Left = rect.Left,
                Top = rect.Top,
                Right = rect.Right,
                Bottom = rect.Bottom,
                RolledUp = placement.RolledUp ? 1 : 0,
                KeepVisible = fence.KeepVisibleOnQuickHide ? 1 : 0,
                ExpandOnHover = fence.ExpandOnHover ? 1 : 0,
                BodyArgb = alpha << 24 | (uint)color.R << 16 | (uint)color.G << 8 | color.B,
                HeaderArgb = light ? 0x30000000u : 0x40000000u,
                TextArgb = _layout.Settings.OledMode ? 0xFFB8BEC8u : light ? 0xFF1E1E24u : 0xFFFFFFFFu,
                Title = TitleOf(fence),
                ScrollRow = viewport?.FirstRow ?? 0,
                ItemCount = members.Count,
                Columns = viewport?.Columns ?? 1,
                VisibleRows = viewport?.Rows ?? 1,
                SlotLeft = viewport?.Left ?? rect.Left,
                SlotTop = viewport?.Top ?? rect.Top,
            });
            _published.Add(fence.Id);
            int order = 0;
            foreach (string member in members)
                if (present is not null && present.TryGetValue(member, out string? canonical))
                {
                    ulong key = ItemIdentity.Key(canonical);
                    if (ownedKeys.Add(key)) owners.Add(new SharedOwner { Key = key, Fence = fences.Count - 1, Order = order++ });
                }
        }
        _publishedGrid = CurrentShellGrid();
        uint sequence = _bridge.Publish(HeaderPixels, FontPixels, _hiddenAll, fences, _publishedGrid, _presentationOpacity, _diagnostic, owners);
        // The module names fences by their index in the publication it acted on. A move or scroll reported after a newer
        // publication still finds the right fence through that publication's sequence.
        _publishedBySequence[sequence] = _published;
        _publishedBySequence.Remove(sequence - PublicationsKept);
    }

    private const uint PublicationsKept = 64;

    /// <summary>The fence at an index of the publication with this sequence, or of the latest one when it is unknown.</summary>
    private Fence? PublishedFence(int index, uint sequence)
    {
        List<Guid> published = _publishedBySequence.GetValueOrDefault(sequence) ?? _published;
        return index >= 0 && index < published.Count ? LayoutEditor.FindFence(_layout, published[index]) : null;
    }

    // The module clamps the title bar and font to the same limits, so both sides snap fences to the same lines.
    private int HeaderPixels => Math.Clamp((int)Math.Round(HeaderDip * Primary.Scale), ShellProtocol.MinHeaderHeight, ShellProtocol.MaxHeaderHeight);
    private int FontPixels => Math.Clamp((int)Math.Round(FontDip * Primary.Scale), ShellProtocol.MinFontHeight, ShellProtocol.MaxFontHeight);

    /// <summary>Cell metrics are needed for scrolling even when Explorer's alignment setting is off.</summary>
    private ShellGrid? CurrentShellGrid() =>
        _snapshot is { } snapshot && Grid(snapshot) is { } grid
            ? new ShellGrid(grid.Origin?.X ?? 0, grid.Origin?.Y ?? 0, grid.CellWidth, grid.CellHeight, grid.Padding, grid.AnchorInset, snapshot.AlignToGrid)
            : null;

    private static string TitleOf(Fence fence)
    {
        string title = fence.CurrentTab.Title.Length > 0 ? fence.CurrentTab.Title : Loc.DefaultFenceTitle;
        if (title.Length < ShellProtocol.TitleLength) return title;
        // Never cut a character made of two UTF-16 units (an emoji, for example) in half.
        int length = ShellProtocol.TitleLength - 1;
        if (char.IsHighSurrogate(title[length - 1])) length--;
        return title[..length];
    }

    // ---------------------------------------------------------------- keeping the icons in their fences

    private DesktopSnapshot? MatchNativeSnapshot(ShellEvent e, IReadOnlyList<(int X, int Y)> points)
    {
        if (_snapshot is null || e.Left != _snapshot.Positions.Count || points.Count != e.Left * 2 || e.Top < 1 || e.Right < 1) return null;
        var positions = ItemIdentity.MatchPositions(_snapshot.Positions.Keys, e.Left, points);
        if (positions is null) return null;
        return _snapshot with { Positions = positions, CellWidth = Math.Max(40, e.Top), CellHeight = Math.Max(40, e.Right), AlignToGrid = (e.Bottom & 1) != 0, AutoArrange = (e.Bottom & 2) != 0, IconSize = Math.Clamp(e.ScreenX, 16, 512) };
    }

    private async Task<DesktopSnapshot?> NativeSnapshot()
    {
        if (_nativeSnapshot is { } ready) { _nativeSnapshot = null; return ready; }
        if (_snapshot is null || _bridge is null) return null;
        var request = new TaskCompletionSource<DesktopSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _snapshotRequest = request;
        _snapshotRequestNumber = _snapshotRequestNumber == int.MaxValue ? 1 : _snapshotRequestNumber + 1;
        try
        {
            if (!_bridge.RequestSnapshot(_snapshotRequestNumber)) return null;
            return await request.Task.WaitAsync(TimeSpan.FromSeconds(1));
        }
        catch (TimeoutException) { return null; }
        finally { _snapshotRequest = null; _nativeSnapshot = null; }
    }

    /// <summary>
    /// Reads where Explorer shows the icons, follows icons the user dragged into or out of fences, sorts new items by the
    /// rules, then moves every fence member into its slot and grows fences that are too small.
    /// </summary>
    private async void Sync()
    {
        if (_shuttingDown || _layoutUnavailable || _bridge is not { IsAttached: true }) return;
        // During an icon drag nothing is read; the end of the drag starts a reading.
        if (_dragActive) return;
        if (_syncing)
        {
            _syncAgain = true;
            return;
        }
        _syncing = true;
        try
        {
            int generation = _dragGeneration;
            long readStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            DesktopSnapshot? native = await NativeSnapshot();
            DesktopSnapshot snapshot = native is null ? await _worker.Run(() => _icons.Read()) : await _worker.Run(() => _icons.RefreshMetadata(native));
            if (_diagnostic) DiagnosticMaxReadMs = Math.Max(DiagnosticMaxReadMs, System.Diagnostics.Stopwatch.GetElapsedTime(readStarted).TotalMilliseconds);
            if (_shuttingDown) return;
            if (generation != _dragGeneration || _dragActive)
            {
                // A drag started or ended while reading; this reading may hold dropped icons without knowing it, so it is
                // dropped and taken again once the drag is over.
                _syncAgain = true;
                return;
            }
            // The dragged icons: those known at the start of the drag, and those found where the drop put them.
            HashSet<string> dragged = _draggedPending;
            dragged.UnionWith(IdsAt(snapshot, _droppedPositions));
            if (_dragUnknown) dragged.UnionWith(snapshot.Positions.Keys);
            _draggedPending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _droppedPositions.Clear();
            _dragUnknown = false;
            IReadOnlyDictionary<string, (int X, int Y)>? previous = _snapshot?.Positions;
            bool firstSnapshot = _snapshot is null;
            _snapshot = snapshot;
            FenceGrid grid = Grid(snapshot);
            var present = snapshot.Positions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (snapshot.AutoArrange)
            {
                // Explorer places every icon itself and ignores the positions fences need. Nothing is moved and no icon
                // changes fences until "Auto arrange icons" is turned off again; repeating moves would only fight Explorer.
                if (!_autoArrangeShown)
                {
                    Log.Write("Explorer arranges the desktop icons automatically; icons are not moved while that is on.");
                    _tray?.ShowBalloon(Loc.ProblemTitle, Loc.AutoArrangeOn, warning: true);
                    _autoArrangeShown = true;
                }
                if (firstSnapshot || CurrentShellGrid() != _publishedGrid) Publish();
                return;
            }
            _autoArrangeShown = false;

            // Only icons the user dragged since the previous reading change fences. Icons Explorer moved by itself go back
            // where they belong, and new files are not in the previous reading, so only the rules decide where they go.
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(Areas(present), snapshot.Positions, previous, dragged, grid);
            // Hover can close before this delayed reading. The source was visible when the drag began, so a drop out
            // of a revealed rolled fence still leaves that fence rather than being mistaken for a hidden icon move.
            _revealedDuringDrag.Clear();
            bool changed = changes.Count > 0;
            if (changed) RecordUndo();
            try
            {
                LayoutEditor.ApplyMembershipChanges(_layout, changes, present);
            }
            catch (ArgumentException ex)
            {
                // The changes are applied all or none. A target that vanished since the reading must not stop the rest of
                // this reading, which still places every fence's icons.
                Log.Write("Applying icon drops failed: " + ex.Message);
                changed = false;
            }
            int before = _layout.Fences.Sum(fence => fence.Tabs.Sum(tab => tab.Items.Count));
            // Items known before this reading are not new, including renamed files, whose history moved to the new name.
            var knownBefore = new HashSet<string>(_layout.KnownItems.Keys, StringComparer.OrdinalIgnoreCase);
            if (_layout.Settings.AutoCategorizeAppsAndGames)
            {
                var fresh = snapshot.Items.Where(item => !_layout.KnownItems.ContainsKey(item.Id)).ToList();
                var created = AppCategories.Organize(_layout, fresh, Loc.CategoryName, includeAssigned: false);
                PlaceCategoryFences(created, snapshot);
                changed |= created.Count > 0;
                if (created.Count > 0) Publish();
            }
            LayoutEditor.RegisterItems(_layout, snapshot.Items, DateTime.Now);
            // The last-seen times decide when a missing item is forgotten. They are saved at least twice a day, so after a
            // crash on an untouched desktop the times on disk are not so old that items still coming back are forgotten.
            if (DateTime.Now - _lastSaved > TimeSpan.FromHours(12)) ScheduleSave();
            // Items gone from the desktop for a month are forgotten, so the item lists do not grow without limit. Right after
            // a start, a sync client or a network desktop may not have brought every item back yet, so nothing is forgotten
            // during the first hour. Like a rename, forgetting is not a layout change the user made: undo does not bring
            // forgotten items back (KeepIdentities forgets them in a restored state too), and it records no undo state.
            DateTime now = DateTime.Now;
            if (now - _startedAt > ForgetSettleTime
                && _layout.KnownItems.Any(pair => !present.Contains(pair.Key) && now - pair.Value > LayoutEditor.ForgetAfter))
            {
                int forgotten = LayoutEditor.ForgetMissingItems(_layout, present, now);
                Log.Write($"Forgot {forgotten} items that were not on the desktop for {LayoutEditor.ForgetAfter.TotalDays} days.");
                changed = true;
            }
            // A fence sorted by name, type or date stays sorted: new, renamed and changed items take their place, also
            // after a restart. Like sorting new items by rules, this records no undo state.
            changed |= LayoutEditor.KeepSortOrders(_layout, ItemsById(snapshot), StringComparer.CurrentCultureIgnoreCase);
            changed |= _layout.Fences.Sum(fence => fence.Tabs.Sum(tab => tab.Items.Count)) != before;
            if (_matchCategoryLayoutsPending)
            {
                _matchCategoryLayoutsPending = false;
                changed |= ApplyMatchingCategoryLayout(snapshot, null);
            }
            else if (MatchingCategoryIds(grid) is { Count: > 1 })
            {
                // A new item that overflows a matched pair adds rows to both, instead of making only one category scroll.
                changed |= ApplyMatchingCategoryLayout(snapshot, knownBefore);
            }

            var targets = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            bool grown = PlaceMembers(snapshot, grid, present, targets);
            MoveStrangersOutOfFences(snapshot, grid, targets);
            if (firstSnapshot || changed || grown || CurrentShellGrid() != _publishedGrid) Publish();
            if (changed || grown) ScheduleSave();
            if (targets.Count > 0)
            {
                long moveStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                bool applied = await _worker.Run(() => _icons.Move(targets, stillCurrent: () => generation == System.Threading.Volatile.Read(ref _dragGeneration)));
                if (!applied || generation != _dragGeneration) { _syncAgain = true; return; }
                // Remember where these icons are now, so the next reading does not take this move for one by the user.
                var positions = new Dictionary<string, (int X, int Y)>(snapshot.Positions, StringComparer.OrdinalIgnoreCase);
                foreach (var (id, target) in targets) positions[id] = target;
                _snapshot = snapshot with { Positions = positions };
                if (_diagnostic) DiagnosticMaxMoveMs = Math.Max(DiagnosticMaxMoveMs, System.Diagnostics.Stopwatch.GetElapsedTime(moveStarted).TotalMilliseconds);
            }
        }
        catch (COMException ex)
        {
            Log.Write("Reading Explorer's desktop failed: " + ex.Message);
            try
            {
                await _worker.Run(() =>
                {
                    _icons.Reset();
                    return true;
                });
            }
            catch (OperationCanceledException) when (_shuttingDown) { }
        }
        catch (OperationCanceledException) when (_shuttingDown) { }
        finally
        {
            _syncing = false;
            if (_syncAgain)
            {
                _syncAgain = false;
                Restart(_syncTimer);
            }
        }
    }

    /// <summary>Ends a drag: its icons may change fences in the next reading. Each drag is taken only once.</summary>
    private void EndDrag(int number, IReadOnlyList<(int X, int Y)> droppedPositions, bool listCut)
    {
        if (number <= _lastEndedDragNumber) return;
        _lastEndedDragNumber = number;
        // Also after the watchdog gave up waiting, the start list of this drag still counts.
        bool knownAtStart = _activeDragNumber == number && _draggedAtStart.Count > 0;
        if (_activeDragNumber == number)
        {
            _draggedPending.UnionWith(_draggedAtStart);
            _draggedAtStart.Clear();
        }
        if (listCut || (!knownAtStart && droppedPositions.Count == 0)) _dragUnknown = true;
        _dragActive = false;
        _dragGeneration++;
        _droppedPositions.AddRange(droppedPositions);
        Restart(_syncTimer);
    }

    private void ResetDrag()
    {
        _dragActive = false;
        _dragGeneration++;
        _activeDragNumber = 0;
        _lastEndedDragNumber = 0;
        _draggedAtStart.Clear();
        _dragUnknown = false;
        _revealedDuringDrag.Clear();
    }

    /// <summary>The icons at the given positions in a reading; a position may be a few pixels off after a snap.</summary>
    private static HashSet<string> IdsAt(DesktopSnapshot snapshot, IReadOnlyList<(int X, int Y)> points)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var point in points)
        {
            string? best = null;
            int bestDistance = int.MaxValue;
            foreach (var (id, position) in snapshot.Positions)
            {
                int distance = Math.Abs(position.X - point.X) + Math.Abs(position.Y - point.Y);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = id;
                }
            }
            // Explorer may have snapped an icon a little away from where Nax-Folders put it; within a third of a cell it is
            // still the same icon, since icons never share a cell.
            if (best is not null && bestDistance <= Math.Max(8, snapshot.CellWidth / 3)) ids.Add(best);
        }
        return ids;
    }

    private List<FenceArea> Areas(ISet<string> present) =>
        _layout.Fences
            // A fence with only folder portal tabs holds no desktop icons, so icons cannot be dropped into it.
            .Where(fence => Current.Fences.ContainsKey(fence.Id) && fence.Tabs.Any(tab => tab.Kind == TabKind.Items))
            .Select(fence =>
            {
                FencePlacement placement = Current.Fences[fence.Id];
                FenceTab tab = ItemsTab(fence);
                return new FenceArea(fence.Id, tab.Id, ToPixels(placement), placement.RolledUp && _hoverExpandedFence != fence.Id && !_revealedDuringDrag.Contains(fence.Id), tab.Items.Where(present.Contains).ToList(), placement.ScrollRow);
            })
            .ToList();

    /// <summary>Places visible rows and keeps at least one complete icon row inside each fence.</summary>
    private bool PlaceMembers(DesktopSnapshot snapshot, FenceGrid grid, ISet<string> present, Dictionary<string, (int X, int Y)> targets)
    {
        bool grown = false;
        var matchedCategories = MatchingCategoryIds(grid);
        int ownerIndex = 0;
        foreach (Fence fence in _layout.Fences)
        {
            if (!Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) continue;
            List<string> members = ItemsTab(fence).Items.Where(present.Contains).ToList();
            PixelRect rect = ToPixels(placement);
            // Fences from before the grid was known, or from another monitor setup, snap to Explorer's grid once. The result
            // is compared after the placement was clamped to its monitor, so a fence that cannot snap stays as it is.
            PixelRect sized = matchedCategories.Contains(fence.Id) ? rect : FenceViewport.FitSize(grid, rect, members.Count, WorkAreaPixels(rect));
            FencePlacement snapped = FromPixels(grid.Snap(sized, WorkAreaPixels(sized)), placement.RolledUp);
            snapped.ScrollRow = placement.ScrollRow;
            if (ToPixels(snapped) != rect)
            {
                Current.Fences[fence.Id] = snapped;
                placement = snapped;
                rect = ToPixels(placement);
                grown = true;
            }
            FenceViewport viewport = FenceViewport.Create(grid, rect, members.Count, placement.ScrollRow);
            int minimumHeight = viewport.Top - rect.Top + grid.CellHeight + grid.Padding / 2;
            if (rect.Height < minimumHeight)
            {
                MonitorInfo monitor = MonitorSetup.Resolve(_monitors, placement.Monitor);
                FencePlacement minimum = placement.Clone();
                minimum.Height = minimumHeight / monitor.Scale;
                if (rect.Bottom == WorkAreaPixels(rect).Bottom) minimum.Y -= minimum.Height - placement.Height;
                placement = MonitorSetup.ClampFence(minimum, monitor);
                Current.Fences[fence.Id] = placement; rect = ToPixels(placement);
                viewport = FenceViewport.Create(grid, rect, members.Count, placement.ScrollRow);
                grown = true;
            }
            if (placement.ScrollRow != viewport.FirstRow) { placement.ScrollRow = viewport.FirstRow; grown = true; }
            for (int index = 0; index < members.Count; index++)
            {
                (int X, int Y) slot = viewport.Position(grid, index, ownerIndex++);
                if (snapshot.Positions[members[index]] != slot) targets[members[index]] = slot;
            }
        }
        return grown;
    }

    /// <summary>
    /// Moves loose icons that lie in a fence (a new file Explorer put there, or an icon that was there before the fence)
    /// to the first free cell outside all fences, so a fence only ever shows its own icons.
    /// </summary>
    private void MoveStrangersOutOfFences(DesktopSnapshot snapshot, FenceGrid grid, Dictionary<string, (int X, int Y)> targets)
    {
        var inFences = _layout.Fences.SelectMany(fence => fence.Tabs).SelectMany(tab => tab.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<PixelRect> fenceRects = Current.Fences.Values.Select(ToPixels).ToList();
        var strangers = snapshot.Positions
            .Where(pair => !inFences.Contains(pair.Key) && !targets.ContainsKey(pair.Key)
                && (FenceViewport.IsParked(pair.Value) || fenceRects.Any(rect => rect.Contains(pair.Value.X - grid.AnchorInset + grid.CellWidth / 2, pair.Value.Y + grid.CellHeight / 2))))
            .Select(pair => pair.Key)
            .ToList();
        if (strangers.Count == 0) return;
        var taken = fenceRects.Select(rect => new RectD(rect.Left, rect.Top, rect.Width, rect.Height)).ToList();
        taken.AddRange(snapshot.Positions.Where(pair => !strangers.Contains(pair.Key)).Select(pair => new RectD(pair.Value.X - grid.AnchorInset, pair.Value.Y, grid.CellWidth, grid.CellHeight)));
        var (originX, originY) = ViewOrigin();
        foreach (string id in strangers)
        {
            var position = snapshot.Positions[id];
            MonitorInfo monitor = FenceViewport.IsParked(position)
                ? Primary
                : MonitorAtScreenPoint(position.X - grid.AnchorInset + grid.CellWidth / 2 + originX, position.Y + grid.CellHeight / 2 + originY);
            RectD area = monitor.WorkAreaDip;
            var workPixels = new RectD(monitor.WorkLeft - originX, monitor.WorkTop - originY, area.Width * monitor.Scale, area.Height * monitor.Scale);
            var (freeX, freeY) = Snapping.FindFreeCell(workPixels, grid.CellWidth, grid.CellHeight, taken);
            targets[id] = ((int)freeX + grid.AnchorInset, (int)freeY);
            taken.Add(new RectD(freeX, freeY, grid.CellWidth, grid.CellHeight));
        }
    }

    private MonitorInfo MonitorAtScreenPoint(int screenX, int screenY) =>
        _monitors.FirstOrDefault(m => screenX >= m.Left && screenX < m.Left + m.Width && screenY >= m.Top && screenY < m.Top + m.Height) ?? Primary;

    // ---------------------------------------------------------------- fence actions

    private void MoveFence(Fence fence, PixelRect rect)
    {
        bool rolled = Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement) && placement.RolledUp;
        int scrollRow = placement?.ScrollRow ?? 0;
        FencePlacement moved = FromPixels(SnapToGrid(rect), rolled);
        // A move that ends where the fence already is changes nothing and gets no undo step. The module still gets the
        // snapped rectangle again, in case its own copy differs by the snap.
        if (placement is not null && ToPixels(moved) == ToPixels(placement))
        {
            Publish();
            return;
        }
        Change(() =>
        {
            Current.Fences[fence.Id] = moved;
            Current.Fences[fence.Id].ScrollRow = scrollRow;
        });
    }

    private void ToggleRoll(Fence fence) => Change(() =>
    {
        if (Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) placement.RolledUp = !placement.RolledUp;
    });

    private void EditFence(Fence fence, Action<Fence> edit) => Change(() =>
    {
        if (LayoutEditor.FindFence(_layout, fence.Id) is { } current) edit(current);
    });

    private void ToggleHideAll()
    {
        _hiddenAll = !_hiddenAll;
        Publish();
    }

    private void NewFence()
    {
        string? title = InputDialog.Ask(Loc.AppName, Loc.FenceNamePrompt, Loc.DefaultFenceTitle);
        if (string.IsNullOrWhiteSpace(title)) return;
        Change(() => LayoutEditor.AddFence(_layout, title.Trim(), Current, NewFencePlacement(Primary, 330, 230)));
    }

    /// <summary>After a rectangle was drawn on the empty desktop, offers a fence there with the loose icons inside it.</summary>
    private void OfferFenceForRectangle(PixelRect rect, int screenX, int screenY)
    {
        if (_messageWindow is null) return;
        var inFences = _layout.Fences.SelectMany(fence => fence.Tabs).SelectMany(tab => tab.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int cellWidth = _snapshot?.CellWidth ?? 75, cellHeight = _snapshot?.CellHeight ?? 75;
        int inset = _snapshot?.AnchorInset ?? 0;
        List<string> inside = (_snapshot?.Positions ?? new Dictionary<string, (int X, int Y)>())
            .Where(pair => !inFences.Contains(pair.Key) && rect.Contains(pair.Value.X - inset + cellWidth / 2, pair.Value.Y + cellHeight / 2))
            .OrderBy(pair => pair.Value.Y / Math.Max(1, cellHeight)).ThenBy(pair => pair.Value.X)
            .Select(pair => pair.Key)
            .ToList();
        using var menu = new NativeMenu();
        if (inside.Count > 0) menu.Add(Loc.CreateFenceWithIcons(inside.Count), () => CreateFenceAt(rect, inside));
        menu.Add(inside.Count > 0 ? Loc.CreateEmptyFenceHere : Loc.CreateFenceHere, () => CreateFenceAt(rect, []));
        menu.ShowAndRun(_messageWindow.Handle, screenX, screenY);
    }

    private void CreateFenceAt(PixelRect rect, List<string> ids)
    {
        string? title = InputDialog.Ask(Loc.AppName, Loc.FenceNamePrompt, Loc.DefaultFenceTitle);
        if (string.IsNullOrWhiteSpace(title)) return;
        Change(() => LayoutEditor.CreateFenceAround(_layout, title.Trim(), Current, FromPixels(SnapToGrid(rect), rolledUp: false), ids));
    }

    private void RemoveFence(Fence fence) => Change(() => LayoutEditor.RemoveFence(_layout, fence.Id));

    private void ShowFenceMenu(Fence fence, int x, int y)
    {
        if (_messageWindow is null) return;
        FencePlacement? placement = Current.Fences.GetValueOrDefault(fence.Id);
        using var menu = new NativeMenu();
        menu.Add(Loc.Rename, () =>
        {
            string? title = InputDialog.Ask(Loc.AppName, Loc.FenceNamePrompt, fence.CurrentTab.Title);
            if (!string.IsNullOrWhiteSpace(title)) EditFence(fence, current => current.CurrentTab.Title = title.Trim());
        });
        menu.AddSeparator();
        NativeMenu colors = menu.AddSubmenu(Loc.Color);
        foreach (var color in FencePalette.Colors)
        {
            colors.Add(Loc.ColorName(color), () => EditFence(fence, current => current.Color = color.Color), isChecked: string.Equals(fence.Color, color.Color, StringComparison.OrdinalIgnoreCase));
        }
        NativeMenu opacity = menu.AddSubmenu(Loc.Opacity);
        foreach (double value in new[] { 0.4, 0.55, 0.7, 0.85, 1.0 })
        {
            opacity.Add($"{value * 100:0} %", () => EditFence(fence, current => current.Opacity = value), isChecked: Math.Abs(fence.Opacity - value) < 0.01);
        }
        NativeMenu sort = menu.AddSubmenu(Loc.SortBy);
        sort.Add(Loc.ManualOrder, () => EditFence(fence, current => ItemsTab(current).Order = ItemOrder.Manual), isChecked: ItemsTab(fence).Order == ItemOrder.Manual);
        sort.AddSeparator();
        foreach (var (order, name) in new[] { (ItemOrder.Name, Loc.ByName), (ItemOrder.Type, Loc.ByType), (ItemOrder.Modified, Loc.ByModified) })
        {
            sort.Add(name, () => EditFence(fence, current =>
            {
                LayoutEditor.SortTab(ItemsTab(current), _snapshot is { } snapshot ? ItemsById(snapshot) : new Dictionary<string, DesktopItem>(), order, StringComparer.CurrentCultureIgnoreCase);
            }), isChecked: ItemsTab(fence).Order == order);
        }
        menu.AddSeparator();
        menu.Add(placement?.RolledUp == true ? Loc.RollDown : Loc.RollUp, () => ToggleRoll(fence));
        menu.Add(Loc.ExpandOnHover, () => EditFence(fence, current => current.ExpandOnHover = !current.ExpandOnHover), isChecked: fence.ExpandOnHover);
        menu.Add(Loc.KeepVisible, () => EditFence(fence, current => current.KeepVisibleOnQuickHide = !current.KeepVisibleOnQuickHide), isChecked: fence.KeepVisibleOnQuickHide);
        if (_monitors.Count > 1)
        {
            NativeMenu monitors = menu.AddSubmenu(Loc.MoveToMonitor);
            string currentMonitor = placement is not null ? MonitorSetup.Resolve(_monitors, placement.Monitor).Key : Primary.Key;
            for (int index = 0; index < _monitors.Count; index++)
            {
                MonitorInfo targetMonitor = _monitors[index];
                monitors.Add(Loc.MonitorName(index + 1, targetMonitor.Primary), () => MoveFenceToMonitor(fence, targetMonitor),
                    isChecked: string.Equals(currentMonitor, targetMonitor.Key, StringComparison.OrdinalIgnoreCase));
            }
        }
        menu.AddSeparator();
        menu.Add(Loc.MatchCategoryLayouts, MatchCategoryLayouts, enabled: HasCategoryPair);
        menu.Add(Loc.DefaultFenceTitle + " …", NewFence);
        menu.Add(Loc.RemoveFence, () => RemoveFence(fence));
        menu.ShowAndRun(_diagnostic && DiagnosticMenuOwner != IntPtr.Zero ? DiagnosticMenuOwner : _messageWindow.Handle, x, y);
    }

    private void MoveFenceToMonitor(Fence fence, MonitorInfo target) => Change(() =>
    {
        if (!Current.Fences.TryGetValue(fence.Id, out FencePlacement? current)) return;
        FencePlacement moved = NewFencePlacement(target, current.Width, current.Height);
        moved.RolledUp = current.RolledUp;
        moved.ScrollRow = current.ScrollRow;
        Current.Fences[fence.Id] = MonitorSetup.ClampFence(moved, target);
    });

    // ---------------------------------------------------------------- tray menu

    private void ShowTrayMenu()
    {
        if (_messageWindow is null) return;
        Win32.GetCursorPos(out Win32.POINT point);
        using var menu = new NativeMenu();
        menu.Add(Loc.DefaultFenceTitle + " …", NewFence);
        menu.Add(Loc.OrganizeDesktop, OrganizeDesktop);
        menu.Add(Loc.SeparateAppsAndGames, () => SeparateAppsAndGames(enableAutoCategorize: true));
        menu.Add(Loc.MatchCategoryLayouts, MatchCategoryLayouts, enabled: HasCategoryPair);
        menu.Add(Loc.SortLoose, SortLoose, enabled: _layout.Rules.Count > 0);
        menu.Add(Loc.Rules, ShowRules);
        NativeMenu layouts = menu.AddSubmenu(Loc.Layouts);
        layouts.Add(Loc.SaveLayout, SaveSnapshot);
        layouts.AddSeparator();
        if (_layout.Snapshots.Count == 0) layouts.Add(Loc.NoLayouts, () => { }, enabled: false);
        foreach (LayoutSnapshot snapshot in _layout.Snapshots)
        {
            NativeMenu item = layouts.AddSubmenu($"{snapshot.Name}  ({snapshot.Created:g})");
            item.Add(Loc.Restore, () => RestoreSnapshot(snapshot.Id));
            item.Add(Loc.Delete, () => Change(() => _layout.Snapshots.RemoveAll(s => s.Id == snapshot.Id)));
        }
        menu.AddSeparator();
        menu.Add(Loc.Undo, Undo, enabled: _history.CanUndo);
        menu.Add(Loc.Redo, Redo, enabled: _history.CanRedo);
        menu.Add(_hiddenAll ? Loc.ShowAll : Loc.HideAll, ToggleHideAll);
        if (_layout.Settings.OledMode)
            menu.Add(Loc.PauseOledFade, () => { _oledFadePaused = !_oledFadePaused; UpdatePresentation(wake: _oledFadePaused); }, isChecked: _oledFadePaused);
        menu.Add(Loc.Settings, ShowSettings);
        menu.AddSeparator();
        menu.Add(Loc.Exit, Exit);
        menu.ShowAndRun(_messageWindow.Handle, point.X, point.Y);
    }

    private List<DesktopItem> LooseItems()
    {
        var inFences = _layout.Fences.SelectMany(fence => fence.Tabs).SelectMany(tab => tab.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (_snapshot?.Items ?? []).Where(item => !inFences.Contains(item.Id)).ToList();
    }

    private void OrganizeDesktop()
    {
        Change(() =>
        {
            IReadOnlyList<Fence> created = StarterFences.Create(_layout, LooseItems(), Loc.StarterTitle, DateTime.Now);
            foreach (Fence fence in created) Current.Fences[fence.Id] = NewFencePlacement(Primary, 330, 230);
        });
    }

    private void SortLoose() => Change(() => LayoutEditor.SortLooseItems(_layout, LooseItems(), DateTime.Now));

    private bool SeparateAppsAndGames(bool enableAutoCategorize = true)
    {
        if (_snapshot is not { } snapshot || !_layoutLoaded || _layoutUnavailable) return false;
        Change(() =>
        {
            LayoutEditor.SaveSnapshot(_layout, Loc.BeforeCategorizing, Current, DateTime.Now);
            var created = AppCategories.Organize(_layout, snapshot.Items, Loc.CategoryName, includeAssigned: true);
            PlaceCategoryFences(created, snapshot);
            if (enableAutoCategorize) _layout.Settings.AutoCategorizeAppsAndGames = true;
        });
        return true;
    }

    private void PlaceCategoryFences(IReadOnlyList<Fence> created, DesktopSnapshot snapshot)
    {
        if (created.Count == 0) return;
        FenceGrid grid = Grid(snapshot);
        var present = snapshot.Positions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var size = CategoryFenceLayout.Create(_layout.Fences.Where(f => f.AutoCategory is ItemCategory.Apps or ItemCategory.Games)
            .Select(f => ItemsTab(f).Items.Count(present.Contains)),
            grid, Primary.WorkWidth / 2, Primary.WorkHeight);
        foreach (Fence fence in created) Current.Fences.Remove(fence.Id);
        foreach (Fence fence in created)
        {
            Current.Fences[fence.Id] = NewFencePlacement(Primary, size.Width / Primary.Scale, size.Height / Primary.Scale);
        }
    }

    private bool HasCategoryPair => _layout.Fences.Any(f => f.AutoCategory == ItemCategory.Apps) && _layout.Fences.Any(f => f.AutoCategory == ItemCategory.Games);

    private HashSet<Guid> MatchingCategoryIds(FenceGrid grid)
    {
        if (!HasCategoryPair) return [];
        var categories = _layout.Fences.Where(f => f.AutoCategory is ItemCategory.Apps or ItemCategory.Games && Current.Fences.ContainsKey(f.Id)).ToArray();
        if (categories.Length < 2) return [];
        PixelRect first = ToPixels(Current.Fences[categories[0].Id]);
        int body = first.Height - grid.HeaderHeight - grid.Padding, cells = first.Width - 2 * grid.Padding;
        if (body < grid.CellHeight || body % grid.CellHeight != 0 ||
            (cells % grid.CellWidth != 0 && (cells - FenceViewport.ScrollbarWidth) % grid.CellWidth != 0)) return [];
        return categories.Length > 1 && categories.Select(f => ToPixels(Current.Fences[f.Id])).Select(r => (r.Width, r.Height)).Distinct().Count() == 1
            ? categories.Select(f => f.Id).ToHashSet() : [];
    }

    public void MatchCategoryLayouts()
    {
        if (!_layoutLoaded) { _matchCategoryLayoutsPending = true; return; }
        if (_layoutUnavailable || !HasCategoryPair) return;
        if (_snapshot is not { } snapshot) { _matchCategoryLayoutsPending = true; return; }
        if (ApplyMatchingCategoryLayout(snapshot, null))
        {
            _dragGeneration++;
            EnsureFencePlacements(); ScheduleSave(); Publish(); Restart(_syncTimer);
        }
    }

    /// <summary>
    /// Gives the Apps and Games fences one layout. Without <paramref name="knownBefore"/> this is the command: it computes
    /// the layout from the item counts, records an undo state and saves a snapshot first. With it, this is the growth
    /// after new items: only fences that new items made overflow decide it, the columns stay and rows are added. Like
    /// sorting new items by rules, that growth records no undo state, so a file that appears does not clear what the
    /// user can redo. A pair that scrolls is never grown again, so a size the user sets back by hand stays.
    /// </summary>
    private bool ApplyMatchingCategoryLayout(DesktopSnapshot snapshot, IReadOnlySet<string>? knownBefore)
    {
        var fences = _layout.Fences.Where(f => f.AutoCategory is ItemCategory.Apps or ItemCategory.Games && Current.Fences.ContainsKey(f.Id)).ToArray();
        if (fences.Length < 2) return false;
        var present = snapshot.Positions.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rectangles = fences.Select(f => ToPixels(Current.Fences[f.Id])).ToArray();
        var areas = rectangles.Select(WorkAreaPixels).ToArray();
        FenceGrid grid = Grid(snapshot);
        var counts = fences.Select(f => ItemsTab(f).Items.Count(present.Contains)).ToArray();
        CategoryFenceLayout size;
        if (knownBefore is null)
        {
            size = CategoryFenceLayout.Create(counts, grid, areas.Min(a => a.Width) / 2, areas.Min(a => a.Height));
        }
        else
        {
            var overflowing = fences.Select((f, i) => (Count: counts[i], Before: ItemsTab(f).Items.Count(id => present.Contains(id) && knownBefore.Contains(id)), Rect: rectangles[i]))
                .Where(entry => CategoryFenceLayout.ShouldGrow(grid, entry.Rect, entry.Before, entry.Count)).Select(entry => entry.Count).ToArray();
            if (overflowing.Length == 0) return false;
            size = CategoryFenceLayout.Grow(CategoryFenceLayout.ColumnsOf(rectangles[0], grid), CategoryFenceLayout.RowsOf(rectangles[0], grid),
                overflowing, counts, grid, areas.Min(a => a.Height));
        }
        var matched = size.Place(rectangles, areas);
        if (matched.SequenceEqual(rectangles)) return false;
        if (knownBefore is null)
        {
            RecordUndo();
            LayoutEditor.SaveSnapshot(_layout, Loc.BeforeMatchingCategories, Current, DateTime.Now);
        }
        bool changed = false;
        for (int i = 0; i < fences.Length; i++)
        {
            if (matched[i] == rectangles[i]) continue;
            FencePlacement previous = Current.Fences[fences[i].Id];
            var next = FromPixels(matched[i], previous.RolledUp);
            next.ScrollRow = previous.ScrollRow;
            Current.Fences[fences[i].Id] = next;
            changed = true;
        }
        return changed;
    }

    private void UpdatePresentation(bool wake = false)
    {
        if (_diagnostic) return; // Observe the user's OLED colors without inactivity hiding the test desktop.
        if (_shuttingDown) return;
        TimeSpan idle = TimeSpan.Zero;
        if (!wake && !WindowsIdleTime.TryRead(out idle)) return;
        int opacity = OledProtection.Opacity(_layout.Settings.OledMode && !_oledFadePaused, idle, _layout.Settings.OledFadeSeconds, _layout.Settings.OledHideSeconds);
        if (opacity == _presentationOpacity) return;
        _presentationOpacity = opacity;
        Publish();
    }

    private void SaveSnapshot()
    {
        string? name = InputDialog.Ask(Loc.Layouts, Loc.LayoutNamePrompt, DateTime.Now.ToString("g"));
        if (string.IsNullOrWhiteSpace(name)) return;
        Change(() => LayoutEditor.SaveSnapshot(_layout, name.Trim(), Current, DateTime.Now));
    }

    private void RestoreSnapshot(Guid id)
    {
        LayoutSnapshot? snapshot = _layout.Snapshots.FirstOrDefault(s => s.Id == id);
        if (snapshot is null) return;
        Change(() => LayoutEditor.RestoreSnapshot(_layout, snapshot, _setupKey, MonitorSetup.Adapt(LayoutJson.Clone(snapshot.Arrangement), _monitors)));
    }

    private void ShowRules()
    {
        if (_layoutUnavailable)
        {
            _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutUnreadable, warning: true);
            return;
        }
        if (_rulesWindow is not null)
        {
            if (_rulesWindow.WindowState == WindowState.Minimized) _rulesWindow.WindowState = WindowState.Normal;
            _rulesWindow.Activate();
            return;
        }
        var window = new RulesWindow(_layout, (rules, applyToNew, sortNow) => Change(() =>
        {
            _layout.Rules = rules;
            _layout.Settings.ApplyRulesToNewItems = applyToNew;
            if (sortNow) LayoutEditor.SortLooseItems(_layout, LooseItems(), DateTime.Now);
        }));
        window.Closed += (_, _) => _rulesWindow = null;
        _rulesWindow = window;
        window.Show();
        window.Activate();
    }

    private void ShowSettings()
    {
        if (_layoutUnavailable)
        {
            _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutUnreadable, warning: true);
            return;
        }
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        var window = new SettingsWindow(_layout.Settings, settings =>
        {
            Change(() => _layout.Settings = settings);
            if (!settings.OledMode) _oledFadePaused = false;
            UpdatePresentation(wake: true);
        }, () => SeparateAppsAndGames(enableAutoCategorize: false));
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }
}
