using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;
using NaxFolders.Native;
using NaxFolders.Services;
using NaxFolders.Views;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace NaxFolders;

/// <summary>
/// Owns the layout and the shell state and keeps the desktop surfaces in step with both. All members run on the UI
/// thread; slow shell work goes to the <see cref="ShellWorker"/>.
/// </summary>
internal sealed class DesktopController
{
    private const int SpiSetWorkArea = 0x002F;
    private static readonly StringComparer NameComparer = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly LayoutStore _store = new(Path.Combine(Log.DataFolder, "layout.json"));
    private readonly UndoHistory _history = new();
    private readonly ShellWorker _worker = new();
    private readonly Dictionary<string, DesktopSurface> _surfaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PortalState> _portals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, Stack<string>> _portalBrowse = [];
    private readonly List<Pending> _pending = [];
    private readonly List<(string Old, string New)> _renames = [];
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _displayTimer;
    private readonly DispatcherTimer _watchdog;
    private readonly uint _taskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");

    private DesktopLayout _layout = new();
    private List<MonitorInfo> _monitors = [];
    private string _setupKey = "";
    private Dictionary<string, ShellEntry> _desktop = new(StringComparer.OrdinalIgnoreCase);
    private HwndSource? _messageWindow;
    private TrayIcon? _tray;
    private IntPtr _progman;
    private DragContext? _drag;
    private DragDropKeyStates _dragKeys;
    private bool _quickHidden;
    private bool _explorerHidesIcons;
    private bool _enumerating;
    private bool _enumerateAgain;
    private bool _saveFailedShown;
    private bool _shuttingDown;
    private string? _renameAfterRender;
    private Guid? _editTitleAfterRender;

    public IconCache Icons { get; }
    public HashSet<string> Selection { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<Guid, double> ScrollOffsets { get; } = [];

    private Arrangement Current => _layout.Arrangements[_setupKey];
    private bool IconsHidden => _quickHidden || _explorerHidesIcons;

    public DesktopController()
    {
        Icons = new IconCache(_worker, _ui);
        _saveTimer = Timer(700, Save);
        _refreshTimer = Timer(250, RefreshDesktop);
        _displayTimer = Timer(800, OnDisplayChanged);
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdog.Tick += (_, _) => Watchdog();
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

    // ---------------------------------------------------------------- start and stop

    public async void Start()
    {
        try
        {
            Log.Write($"Start {typeof(DesktopController).Assembly.GetName().Version}.");
            LoadResult load = _store.Load();
            _layout = load.Layout;
            Log.Write($"Layout {load.Status}: {_layout.Fences.Count} fences, {_layout.Rules.Count} rules.");
            _monitors = Monitors.Enumerate();
            EnsureArrangement();
            CreateMessageWindow();
            _tray = new TrayIcon(_messageWindow!.Handle, Loc.AppName);
            ReportLoad(load);

            List<ShellEntry> entries = await _worker.Run(ShellItems.EnumerateDesktop);
            if (load.Status == LoadStatus.New)
            {
                Dictionary<string, Win32.POINT> positions = await _worker.Run(ExplorerDesktop.ReadIconPositions);
                ImportExplorerPositions(positions);
                Log.Write($"First start: {positions.Count} icon positions taken over from Explorer.");
            }
            ApplyEntries(entries);
            LayoutEditor.ForgetMissingItems(_layout, _desktop.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), DateTime.Now);

            _explorerHidesIcons = !ExplorerDesktop.ExplorerShowsIcons();
            _progman = ExplorerDesktop.Progman;
            if (!ExplorerDesktop.HideIcons()) Log.Write("Explorer's desktop icon list was not found; it stays as it is.");
            StartGuard();
            CreateSurfaces();
            Render();
            StartWatchers();
            _watchdog.Start();
            ScheduleSave();
            if (load.Status == LoadStatus.New) _tray.ShowBalloon(Loc.WelcomeTitle, Loc.WelcomeText);
        }
        catch (Exception ex)
        {
            Log.Write("Start failed: " + ex);
            ExplorerDesktop.RestoreIcons();
            Application.Current.Shutdown(1);
        }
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
            case LoadStatus.Damaged:
                Log.Write($"Layout damaged ({load.Error}); copy at {load.DamagedCopyPath}.");
                _tray?.ShowBalloon(Loc.ProblemTitle, Loc.LayoutDamaged(Path.GetFileName(load.DamagedCopyPath ?? "")), warning: true);
                break;
        }
    }

    /// <summary>
    /// Starts a small watcher process that gives Explorer its icons back if this process ends without doing it itself,
    /// for example when it is killed in Task Manager.
    /// </summary>
    private static void StartGuard()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{Program.GuardArgument} {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception ex)
        {
            Log.Write("The guard process could not start: " + ex.Message);
        }
    }

    public void Shutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _watchdog.Stop();
        _saveTimer.Stop();
        Save();
        foreach (FileSystemWatcher watcher in _watchers) watcher.Dispose();
        foreach (PortalState portal in _portals.Values) portal.Dispose();
        foreach (DesktopSurface surface in _surfaces.Values) surface.Close();
        _surfaces.Clear();
        ExplorerDesktop.RestoreIcons();
        _tray?.Dispose();
        _worker.Dispose();
        Log.Write("Stopped; Explorer's icons are back.");
    }

    public void Exit()
    {
        Shutdown();
        Application.Current.Shutdown();
    }

    /// <summary>A second start of the app shows hidden icons and opens the settings.</summary>
    public void ShowFromSecondStart()
    {
        if (_quickHidden) ToggleQuickHide();
        ShowSettings();
    }

    // ---------------------------------------------------------------- windows and system messages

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
        if (ShellMenuHost.TryHandle(message, wParam, lParam, out IntPtr menuResult))
        {
            handled = true;
            return menuResult;
        }
        if (message == TrayIcon.CallbackMessage)
        {
            int trayEvent = TrayIcon.EventOf(lParam);
            if (trayEvent is Win32.WM_CONTEXTMENU or Win32.WM_RBUTTONUP or Win32.WM_LBUTTONUP or 0x400 /* NIN_SELECT */ or 0x401 /* NIN_KEYSELECT */)
            {
                _ui.BeginInvoke(ShowTrayMenu);
            }
            handled = true;
            return IntPtr.Zero;
        }
        if (message == (int)_taskbarCreated)
        {
            Log.Write("Explorer restarted.");
            _ui.BeginInvoke(OnExplorerRestarted);
        }
        else if (message == Win32.WM_DISPLAYCHANGE || (message == Win32.WM_SETTINGCHANGE && (int)wParam == SpiSetWorkArea))
        {
            Restart(_displayTimer);
        }
        else if (message == Win32.WM_SETTINGCHANGE)
        {
            // For example "show hidden files" or the desktop icon settings.
            Restart(_refreshTimer);
        }
        return IntPtr.Zero;
    }

    private void OnExplorerRestarted()
    {
        _tray?.Add();
        _progman = ExplorerDesktop.Progman;
        ExplorerDesktop.HideIcons();
        CreateSurfaces();
        Render();
    }

    private void Watchdog()
    {
        IntPtr progman = ExplorerDesktop.Progman;
        if (progman != _progman && progman != IntPtr.Zero)
        {
            OnExplorerRestarted();
            return;
        }
        // Explorer shows its icon list again after some changes (and after a restart).
        ExplorerDesktop.HideIcons();
        bool explorerHides = !ExplorerDesktop.ExplorerShowsIcons();
        if (explorerHides != _explorerHidesIcons)
        {
            _explorerHidesIcons = explorerHides;
            foreach (DesktopSurface surface in _surfaces.Values) surface.ApplyHidden(IconsHidden);
        }
        foreach (DesktopSurface surface in _surfaces.Values)
        {
            if (!surface.IsVisible) surface.Show();
        }
    }

    private void OnDisplayChanged()
    {
        _monitors = Monitors.Enumerate();
        if (_monitors.Count == 0) return;
        string before = _setupKey;
        EnsureArrangement();
        Log.Write($"Displays changed: {before} -> {_setupKey}.");
        CreateSurfaces();
        Render();
        ScheduleSave();
    }

    /// <summary>Makes one surface per monitor, reusing those whose monitor is still there.</summary>
    private void CreateSurfaces()
    {
        foreach (DesktopSurface surface in _surfaces.Values) surface.Close();
        _surfaces.Clear();
        _progman = ExplorerDesktop.Progman;
        foreach (MonitorInfo monitor in _monitors)
        {
            var surface = new DesktopSurface(this, monitor);
            // Owned by the desktop window, so the surface always stays above the wallpaper.
            if (_progman != IntPtr.Zero) new WindowInteropHelper(surface).Owner = _progman;
            surface.Show();
            _surfaces[monitor.Key] = surface;
        }
    }

    // ---------------------------------------------------------------- arrangement and layout state

    /// <summary>Selects or creates the arrangement for the current monitors and makes sure every fence has a place in it.</summary>
    private void EnsureArrangement()
    {
        _setupKey = MonitorSetup.KeyOf(_monitors);
        if (!_layout.Arrangements.TryGetValue(_setupKey, out Arrangement? arrangement))
        {
            Arrangement? source = _layout.Arrangements.GetValueOrDefault(_layout.LastSetup) ?? _layout.Arrangements.Values.LastOrDefault();
            arrangement = source is null ? new Arrangement() : MonitorSetup.Adapt(source, _monitors);
            _layout.Arrangements[_setupKey] = arrangement;
        }
        // Same monitors, but the taskbar may have moved: keep the current work areas.
        arrangement.Monitors = _monitors.Select(monitor => LayoutJson.Clone(monitor)).ToList();
        _layout.LastSetup = _setupKey;
        EnsureFencePlacements();
    }

    private void EnsureFencePlacements()
    {
        Arrangement arrangement = Current;
        foreach (Fence fence in _layout.Fences)
        {
            if (arrangement.Fences.TryGetValue(fence.Id, out FencePlacement? placement))
            {
                MonitorInfo monitor = MonitorSetup.Resolve(_monitors, placement.Monitor);
                arrangement.Fences[fence.Id] = MonitorSetup.ClampFence(placement, monitor);
            }
            else
            {
                arrangement.Fences[fence.Id] = NewFencePlacement(MonitorSetup.PrimaryOf(_monitors), 320, 220);
            }
        }
        foreach (Guid stale in arrangement.Fences.Keys.Where(id => LayoutEditor.FindFence(_layout, id) is null).ToList()) arrangement.Fences.Remove(stale);
    }

    private FencePlacement NewFencePlacement(MonitorInfo monitor, double width, double height)
    {
        RectD spot = Snapping.FindFreeFenceSpot(monitor.WorkAreaDip, width, height, FenceRectsOn(monitor.Key, null).ToList(), margin: 20);
        return new FencePlacement { Monitor = monitor.Key, X = spot.X, Y = spot.Y, Width = spot.Width, Height = spot.Height };
    }

    private IEnumerable<RectD> FenceRectsOn(string monitorKey, Guid? except)
    {
        if (!_layout.Arrangements.TryGetValue(_setupKey, out Arrangement? arrangement)) yield break;
        foreach (var (id, placement) in arrangement.Fences)
        {
            if (id == except || MonitorSetup.Resolve(_monitors, placement.Monitor).Key != monitorKey) continue;
            yield return new RectD(placement.X, placement.Y, placement.Width, placement.RolledUp ? FenceView.HeaderHeight : placement.Height);
        }
    }

    public IEnumerable<RectD> OtherFenceRects(DesktopSurface surface, Guid except) => FenceRectsOn(surface.Monitor.Key, except).ToList();

    private Size Cell => IconTile.CellSize(_layout.Settings.IconSize);

    /// <summary>The grid area for loose icons on a monitor.</summary>
    private static RectD IconArea(MonitorInfo monitor)
    {
        RectD work = monitor.WorkAreaDip;
        return new RectD(work.X + 6, work.Y + 6, Math.Max(1, work.Width - 12), Math.Max(1, work.Height - 12));
    }

    /// <summary>Cells already used on a monitor: fences and loose icons, except the given ones.</summary>
    private List<RectD> TakenOn(MonitorInfo monitor, ISet<string>? except)
    {
        Size cell = Cell;
        var taken = FenceRectsOn(monitor.Key, null).ToList();
        foreach (var (id, placement) in Current.Icons)
        {
            if (except?.Contains(id) == true || !_desktop.ContainsKey(id)) continue;
            if (MonitorSetup.Resolve(_monitors, placement.Monitor).Key != monitor.Key) continue;
            taken.Add(new RectD(placement.X, placement.Y, cell.Width, cell.Height));
        }
        return taken;
    }

    /// <summary>Gives every desktop item that is in no fence and has no position a free grid cell on the main monitor.</summary>
    private void EnsureHomes()
    {
        var inFences = InFences();
        foreach (string id in _desktop.Keys.Where(id => !inFences.Contains(id) && !Current.Icons.ContainsKey(id)).ToList())
        {
            MonitorInfo monitor = MonitorSetup.PrimaryOf(_monitors);
            var (x, y) = Snapping.FindFreeCell(IconArea(monitor), Cell.Width, Cell.Height, TakenOn(monitor, null));
            Current.Icons[id] = new IconPlacement { Monitor = monitor.Key, X = x, Y = y };
        }
    }

    private HashSet<string> InFences() =>
        _layout.Fences.SelectMany(fence => fence.Tabs).Where(tab => tab.Kind == TabKind.Items).SelectMany(tab => tab.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void ImportExplorerPositions(Dictionary<string, Win32.POINT> positions)
    {
        foreach (var (id, point) in positions)
        {
            MonitorInfo? monitor = MonitorAt(new Point(point.X, point.Y));
            if (monitor is null) continue;
            Current.Icons[id] = new IconPlacement { Monitor = monitor.Key, X = (point.X - monitor.Left) / monitor.Scale, Y = (point.Y - monitor.Top) / monitor.Scale };
        }
    }

    private MonitorInfo? MonitorAt(Point screenPixels) =>
        _monitors.FirstOrDefault(m => screenPixels.X >= m.Left && screenPixels.X < m.Left + m.Width && screenPixels.Y >= m.Top && screenPixels.Y < m.Top + m.Height);

    /// <summary>Records the state for undo, applies a change, then saves and redraws.</summary>
    private void Change(Action mutate, bool undoable = true)
    {
        if (undoable) _history.Record(LayoutJson.Serialize(_layout));
        mutate();
        EnsureFencePlacements();
        EnsureHomes();
        ScheduleSave();
        Render();
    }

    public void Undo()
    {
        string? state = _history.Undo(LayoutJson.Serialize(_layout));
        if (state is not null) ReplaceLayout(state);
    }

    public void Redo()
    {
        string? state = _history.Redo(LayoutJson.Serialize(_layout));
        if (state is not null) ReplaceLayout(state);
    }

    private void ReplaceLayout(string state)
    {
        _layout = LayoutJson.Deserialize(state);
        EnsureArrangement();
        EnsureHomes();
        ScheduleSave();
        Render();
    }

    private void ScheduleSave() => Restart(_saveTimer);

    private void Save()
    {
        try
        {
            if (_store.Save(_layout)) _saveFailedShown = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Write("Saving the layout failed: " + ex.Message);
            if (!_saveFailedShown) _tray?.ShowBalloon(Loc.ProblemTitle, Loc.SaveFailed, warning: true);
            _saveFailedShown = true;
        }
    }

    // ---------------------------------------------------------------- desktop items

    private void StartWatchers()
    {
        foreach (string folder in new[] { ShellItems.UserDesktop, ShellItems.CommonDesktop }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                };
                watcher.Created += (_, _) => _ui.BeginInvoke(() => Restart(_refreshTimer));
                watcher.Deleted += (_, _) => _ui.BeginInvoke(() => Restart(_refreshTimer));
                watcher.Changed += (_, _) => _ui.BeginInvoke(() => Restart(_refreshTimer));
                watcher.Renamed += (_, e) => _ui.BeginInvoke(() =>
                {
                    _renames.Add((e.OldFullPath, e.FullPath));
                    Restart(_refreshTimer);
                });
                watcher.Error += (_, _) => _ui.BeginInvoke(() => Restart(_refreshTimer));
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Write($"Watching {folder} failed: {ex.Message}");
            }
        }
    }

    private async void RefreshDesktop()
    {
        if (_shuttingDown) return;
        if (_enumerating)
        {
            _enumerateAgain = true;
            return;
        }
        _enumerating = true;
        try
        {
            List<ShellEntry> entries = await _worker.Run(ShellItems.EnumerateDesktop);
            if (_shuttingDown) return;
            ApplyEntries(entries);
            foreach (ShellEntry entry in entries.Where(entry => entry.Kind == ItemKind.Virtual)) Icons.Forget(entry.Id);
            ScheduleSave();
            Render();
        }
        catch (Exception ex)
        {
            Log.Write("Reading the desktop failed: " + ex.Message);
        }
        finally
        {
            _enumerating = false;
            if (_enumerateAgain)
            {
                _enumerateAgain = false;
                Restart(_refreshTimer);
            }
        }
    }

    /// <summary>Takes a fresh list of desktop items: follows renames, places expected new items and applies the rules.</summary>
    private void ApplyEntries(List<ShellEntry> entries)
    {
        foreach (var (oldId, newId) in _renames)
        {
            LayoutEditor.RenameItem(_layout, oldId, newId);
            if (Selection.Remove(oldId)) Selection.Add(newId);
        }
        _renames.Clear();

        Dictionary<string, ShellEntry> previous = _desktop;
        _desktop = new Dictionary<string, ShellEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ShellEntry entry in entries) _desktop[entry.Id] = entry;

        _pending.RemoveAll(pending => pending.Expires < DateTime.Now);
        int sequence = 0;
        foreach (ShellEntry entry in entries.Where(entry => previous.Count > 0 && !previous.ContainsKey(entry.Id)))
        {
            Pending? pending = _pending.FirstOrDefault(p => string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
                ?? _pending.FirstOrDefault(p => p.Id is null);
            if (pending is null) continue;
            _pending.Remove(pending);
            ApplyPending(pending, entry.Id, sequence++);
        }

        LayoutEditor.RegisterItems(_layout, entries.Select(entry => entry.ToItem()).ToList(), DateTime.Now);
        EnsureHomes();
    }

    private void ApplyPending(Pending pending, string id, int sequence)
    {
        if (pending.FenceId is { } fenceId && pending.TabId is { } tabId && LayoutEditor.FindFence(_layout, fenceId)?.Tabs.Any(tab => tab.Id == tabId && tab.Kind == TabKind.Items) == true)
        {
            LayoutEditor.MoveItemsToTab(_layout, [id], fenceId, tabId, pending.Index);
        }
        else if (pending.Loose is { } loose)
        {
            MonitorInfo monitor = MonitorSetup.Resolve(_monitors, loose.Monitor);
            var placement = new IconPlacement { Monitor = loose.Monitor, X = loose.X, Y = loose.Y + (pending.Id is null ? sequence * Cell.Height : 0) };
            placement = FreeCellNear(monitor, placement.X, placement.Y, new HashSet<string>(StringComparer.OrdinalIgnoreCase), []);
            LayoutEditor.MakeLoose(_layout, Current, new Dictionary<string, IconPlacement> { [id] = placement });
        }
        if (pending.BeginRename) _renameAfterRender = id;
    }

    /// <summary>Items a tab shows: the desktop items of an items tab, or the current folder of a portal (null while unavailable).</summary>
    public IReadOnlyList<ShellEntry>? EntriesOf(FenceView view)
    {
        if (view.Tab.Kind == TabKind.Items)
        {
            return view.Tab.Items.Select(id => _desktop.GetValueOrDefault(id)).OfType<ShellEntry>().ToList();
        }
        string path = view.PortalPath!;
        if (!_portals.TryGetValue(path, out PortalState? portal))
        {
            portal = new PortalState(path);
            _portals[path] = portal;
            LoadPortal(portal);
        }
        if (portal.Failed) return null;
        IEnumerable<ShellEntry> entries = portal.Entries ?? [];
        IOrderedEnumerable<ShellEntry> folders = entries.OrderBy(entry => entry.Kind == ItemKind.Folder ? 0 : 1);
        return (view.Tab.Order switch
        {
            ItemOrder.Type => folders.ThenBy(entry => Path.GetExtension(entry.Id), StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Name, NameComparer),
            ItemOrder.Modified => folders.ThenByDescending(entry => entry.Modified),
            _ => folders.ThenBy(entry => entry.Name, NameComparer),
        }).ToList();
    }

    private async void LoadPortal(PortalState portal)
    {
        if (portal.Loading)
        {
            portal.LoadAgain = true;
            return;
        }
        portal.Loading = true;
        try
        {
            List<ShellEntry>? entries = await _worker.Run(() => ShellItems.EnumerateFolder(portal.Path));
            portal.Entries = entries;
            portal.Failed = entries is null;
            if (!portal.Failed && portal.Watcher is null) WatchPortal(portal);
        }
        catch (Exception ex)
        {
            Log.Write($"Reading {portal.Path} failed: {ex.Message}");
            portal.Failed = true;
        }
        finally
        {
            portal.Loading = false;
        }
        if (portal.LoadAgain)
        {
            portal.LoadAgain = false;
            LoadPortal(portal);
        }
        if (!_shuttingDown) Render();
    }

    private void WatchPortal(PortalState portal)
    {
        try
        {
            var watcher = new FileSystemWatcher(portal.Path)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes,
            };
            var debounce = Timer(400, () => LoadPortal(portal));
            FileSystemEventHandler changed = (_, _) => _ui.BeginInvoke(() => Restart(debounce));
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (_, _) => _ui.BeginInvoke(() => Restart(debounce));
            watcher.EnableRaisingEvents = true;
            portal.Watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Write($"Watching {portal.Path} failed: {ex.Message}");
        }
    }

    public string PortalBrowsePath(FenceTab tab) =>
        _portalBrowse.TryGetValue(tab.Id, out Stack<string>? stack) && stack.Count > 0 ? stack.Peek() : tab.FolderPath!;

    public bool PortalCanGoBack(FenceTab tab) => _portalBrowse.TryGetValue(tab.Id, out Stack<string>? stack) && stack.Count > 0;

    public void PortalBack(FenceTab tab)
    {
        if (_portalBrowse.TryGetValue(tab.Id, out Stack<string>? stack) && stack.Count > 0) stack.Pop();
        Render();
    }

    private void PortalOpen(FenceTab tab, string folder)
    {
        if (!_portalBrowse.TryGetValue(tab.Id, out Stack<string>? stack)) _portalBrowse[tab.Id] = stack = new Stack<string>();
        stack.Push(folder);
        ScrollOffsets.Remove(tab.Id);
        Render();
    }

    // ---------------------------------------------------------------- rendering

    public int IconSizeFor(Fence fence) => fence.IconSize > 0 ? fence.IconSize : _layout.Settings.IconSize;

    /// <summary>Redraws every surface from the layout.</summary>
    private void Render()
    {
        if (_shuttingDown || _surfaces.Count == 0) return;
        var inFences = InFences();
        var activePortals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DesktopSurface surface in _surfaces.Values)
        {
            var fences = new List<(Fence, FencePlacement)>();
            foreach (Fence fence in _layout.Fences)
            {
                if (!Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) continue;
                if (MonitorSetup.Resolve(_monitors, placement.Monitor).Key != surface.Monitor.Key) continue;
                fences.Add((fence, placement));
                if (fence.CurrentTab.Kind == TabKind.Portal) activePortals.Add(PortalBrowsePath(fence.CurrentTab));
            }
            var loose = new List<(ShellEntry, IconPlacement)>();
            foreach (ShellEntry entry in _desktop.Values)
            {
                if (inFences.Contains(entry.Id) || !Current.Icons.TryGetValue(entry.Id, out IconPlacement? placement)) continue;
                if (MonitorSetup.Resolve(_monitors, placement.Monitor).Key != surface.Monitor.Key) continue;
                loose.Add((entry, placement));
            }
            surface.Build(fences, loose, _layout.Settings.IconSize, IconsHidden);
        }
        foreach (string unused in _portals.Keys.Where(path => !activePortals.Contains(path)).ToList())
        {
            _portals[unused].Dispose();
            _portals.Remove(unused);
        }
        Selection.RemoveWhere(id => !_surfaces.Values.Any(surface => surface.Tiles.Any(tile => string.Equals(tile.Entry.Id, id, StringComparison.OrdinalIgnoreCase))));
        UpdateSelection();

        if (_renameAfterRender is not null || _editTitleAfterRender is not null)
        {
            string? rename = _renameAfterRender;
            Guid? title = _editTitleAfterRender;
            _renameAfterRender = null;
            _editTitleAfterRender = null;
            _ui.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (rename is not null) FindTile(rename)?.BeginRename();
                if (title is { } fenceId) _surfaces.Values.SelectMany(surface => surface.Fences).FirstOrDefault(view => view.Fence.Id == fenceId)?.BeginTitleEdit();
            });
        }
    }

    private IconTile? FindTile(string id) =>
        _surfaces.Values.SelectMany(surface => surface.Tiles).FirstOrDefault(tile => string.Equals(tile.Entry.Id, id, StringComparison.OrdinalIgnoreCase));

    public IconTile CreateTile(ShellEntry entry, FenceView? fence, int iconSize, Brush foreground, DesktopSurface surface)
    {
        var tile = new IconTile(entry, fence, iconSize, foreground) { IsSelected = Selection.Contains(entry.Id) };
        int pixels = (int)Math.Round(iconSize * surface.Monitor.Scale);
        Icons.Request(entry.Id, pixels, entry.Modified, tile.SetImage);
        tile.Pressed += (t, _) => OnTilePressed(t, surface);
        tile.Released += (t, _) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Selection.Count > 1) SelectTiles([t], add: false);
        };
        tile.Activated += t => OpenTile(t, surface);
        tile.DragRequested += (t, grab) => StartDrag(surface, t, grab);
        tile.RenameCommitted += (t, name) => Rename(t.Entry, name, surface);
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowItemMenu(tile, surface, surface.ScreenPointOf(e));
        };
        surface.RegisterTile(tile);
        return tile;
    }

    // ---------------------------------------------------------------- selection and item actions

    private void OnTilePressed(IconTile tile, DesktopSurface surface)
    {
        surface.Root.Focus();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (!Selection.Remove(tile.Entry.Id)) Selection.Add(tile.Entry.Id);
            UpdateSelection();
        }
        else if (!Selection.Contains(tile.Entry.Id))
        {
            SelectTiles([tile], add: false);
        }
    }

    public void SelectTiles(IEnumerable<IconTile> tiles, bool add)
    {
        if (!add) Selection.Clear();
        foreach (IconTile tile in tiles) Selection.Add(tile.Entry.Id);
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        foreach (DesktopSurface surface in _surfaces.Values)
        {
            foreach (IconTile tile in surface.Tiles) tile.IsSelected = Selection.Contains(tile.Entry.Id);
        }
    }

    /// <summary>The selected items in on-screen order.</summary>
    private List<string> SelectedIds() =>
        _surfaces.Values.SelectMany(surface => surface.Tiles).Select(tile => tile.Entry.Id)
            .Where(Selection.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private void OpenTile(IconTile tile, DesktopSurface surface)
    {
        if (tile.Fence is { PortalPath: not null } fence && tile.Entry.Kind == ItemKind.Folder && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            PortalOpen(fence.Tab, tile.Entry.Id);
            return;
        }
        ShellItems.Open(tile.Entry.Id, surface.Handle);
    }

    private void Rename(ShellEntry entry, string name, DesktopSurface surface)
    {
        try
        {
            ShellItems.Rename(entry.Id, name, surface.Handle);
        }
        catch (Exception ex)
        {
            Log.Write($"Renaming {entry.Id} failed: {ex.Message}");
        }
        Restart(_refreshTimer);
    }

    private void ShowItemMenu(IconTile tile, DesktopSurface surface, Point screen)
    {
        if (!Selection.Contains(tile.Entry.Id)) SelectTiles([tile], add: false);
        List<string> ids = SelectedIds();
        if (ids.Count == 0) ids = [tile.Entry.Id];
        List<string> desktopIds = ids.Where(_desktop.ContainsKey).ToList();
        HashSet<string> inFences = InFences();
        ShellMenus.ShowItemMenu(surface.Handle, ids, (int)screen.X, (int)screen.Y, menu =>
        {
            List<string> fenced = desktopIds.Where(inFences.Contains).ToList();
            if (fenced.Count > 0) menu.Add(Loc.TakeOutOfFence, () => TakeOutOfFences(fenced, surface.Monitor));
            var targets = _layout.Fences.SelectMany(fence => fence.Tabs.Where(tab => tab.Kind == TabKind.Items).Select(tab => (fence, tab))).ToList();
            if (desktopIds.Count > 0 && targets.Count > 0)
            {
                NativeMenu move = menu.AddSubmenu(Loc.MoveToFence);
                foreach (var (fence, tab) in targets)
                {
                    string label = fence.Tabs.Count > 1 ? $"{TitleOf(fence, fence.Tabs[0])} › {TitleOf(fence, tab)}" : TitleOf(fence, tab);
                    move.Add(label, () => Change(() => LayoutEditor.MoveItemsToTab(_layout, desktopIds, fence.Id, tab.Id, int.MaxValue)));
                }
            }
        }, verb =>
        {
            if (!string.Equals(verb, "rename", StringComparison.OrdinalIgnoreCase)) return false;
            tile.BeginRename();
            return true;
        });
    }

    private static string TitleOf(Fence fence, FenceTab tab) =>
        tab.Title.Length > 0 ? tab.Title : tab.FolderPath is { } path ? Path.GetFileName(path.TrimEnd('\\')) : Loc.DefaultFenceTitle;

    private void TakeOutOfFences(List<string> ids, MonitorInfo monitor)
    {
        Change(() =>
        {
            var placements = new Dictionary<string, IconPlacement>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ids)
            {
                var (x, y) = Snapping.FindFreeCell(IconArea(monitor), Cell.Width, Cell.Height,
                    [.. TakenOn(monitor, null), .. placements.Values.Select(p => new RectD(p.X, p.Y, Cell.Width, Cell.Height))]);
                placements[id] = new IconPlacement { Monitor = monitor.Key, X = x, Y = y };
            }
            LayoutEditor.MakeLoose(_layout, Current, placements);
        });
    }

    public void OnKey(DesktopSurface surface, KeyEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.TextBox) return;
        List<string> ids = SelectedIds();
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Delete when ids.Count > 0:
                ShellMenus.InvokeVerb(surface.Handle, ids, "delete");
                break;
            case Key.F2 when ids.Count == 1:
                FindTile(ids[0])?.BeginRename();
                break;
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && ids.Count > 0:
                ShellMenus.InvokeVerb(surface.Handle, ids, "properties");
                break;
            case Key.Enter:
                foreach (string id in ids) ShellItems.Open(id, surface.Handle);
                break;
            case Key.F5:
                Icons.Clear();
                Restart(_refreshTimer);
                break;
            case Key.A when control:
                SelectTiles(surface.Tiles.Where(tile => tile.IsVisible), add: false);
                break;
            case Key.C when control && ids.Count > 0:
                ShellMenus.InvokeVerb(surface.Handle, ids, "copy");
                break;
            case Key.X when control && ids.Count > 0:
                ShellMenus.InvokeVerb(surface.Handle, ids, "cut");
                break;
            case Key.V when control:
                ShellMenus.InvokeBackgroundVerb(surface.Handle, "paste");
                break;
            case Key.Z when control:
                Undo();
                break;
            case Key.Y when control:
                Redo();
                break;
            case Key.Escape:
                SelectTiles([], add: false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// After a selection rectangle on the empty desktop, offers to turn it into a fence that takes the selected loose
    /// icons. Small rectangles that only select a few icons offer nothing, so normal selecting stays undisturbed.
    /// </summary>
    public void OnSelectionRectangle(DesktopSurface surface, RectD rect, Point screen)
    {
        if (rect.Width < MonitorSetup.MinFenceWidth || rect.Height < MonitorSetup.MinFenceHeight) return;
        var inFences = InFences();
        // In reading order of their desktop positions, so the fence shows them as they stood.
        List<string> loose = SelectedIds()
            .Where(id => _desktop.ContainsKey(id) && !inFences.Contains(id))
            .OrderBy(id => Current.Icons.TryGetValue(id, out IconPlacement? p) ? Math.Round(p.Y / Cell.Height) : double.MaxValue)
            .ThenBy(id => Current.Icons.TryGetValue(id, out IconPlacement? p) ? p.X : double.MaxValue)
            .ToList();
        MonitorInfo monitor = surface.Monitor;
        using var menu = new NativeMenu();
        if (loose.Count > 0) menu.Add(Loc.CreateFenceWithIcons(loose.Count), () => CreateFenceFromRectangle(monitor, rect, loose));
        menu.Add(loose.Count > 0 ? Loc.CreateEmptyFenceHere : Loc.CreateFenceHere, () => CreateFenceFromRectangle(monitor, rect, []));
        menu.ShowAndRun(surface.Handle, (int)screen.X, (int)screen.Y);
    }

    private void CreateFenceFromRectangle(MonitorInfo monitor, RectD rect, List<string> ids)
    {
        Change(() =>
        {
            var placement = new FencePlacement { Monitor = monitor.Key, X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height };
            Fence fence = LayoutEditor.CreateFenceAround(_layout, Loc.DefaultFenceTitle, Current, MonitorSetup.ClampFence(placement, monitor), ids);
            _editTitleAfterRender = fence.Id;
        });
    }

    public void OnDesktopDoubleClick()
    {
        if (_layout.Settings.QuickHideOnDoubleClick || _quickHidden) ToggleQuickHide();
    }

    public void ToggleQuickHide()
    {
        _quickHidden = !_quickHidden;
        foreach (DesktopSurface surface in _surfaces.Values) surface.ApplyHidden(IconsHidden);
    }

    // ---------------------------------------------------------------- drag and drop

    private void StartDrag(DesktopSurface surface, IconTile tile, Point grab)
    {
        if (!Selection.Contains(tile.Entry.Id)) SelectTiles([tile], add: false);
        List<string> ids = SelectedIds();
        if (ids.Count == 0) ids = [tile.Entry.Id];
        ComDataObject? data = ShellItems.CreateDataObject(ids);
        if (data is null) return;
        var loose = new Dictionary<string, IconPlacement>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in ids)
        {
            if (Current.Icons.TryGetValue(id, out IconPlacement? placement) && !InFences().Contains(id)) loose[id] = placement;
        }
        _drag = new DragContext(ids, tile.Entry.Id, grab, tile.Fence?.PortalPath, loose);
        try
        {
            ShellNative.SHDoDragDrop(surface.Handle, data, IntPtr.Zero, ShellNative.DROPEFFECT_COPY | ShellNative.DROPEFFECT_MOVE | ShellNative.DROPEFFECT_LINK, out _);
        }
        finally
        {
            _drag = null;
            ShellNative.Release(data);
            foreach (DesktopSurface each in _surfaces.Values) each.HideMarkers();
        }
    }

    private bool DragIsDesktopOnly => _drag is not null && _drag.Ids.All(_desktop.ContainsKey);

    public void OnDragOver(DesktopSurface surface, DragEventArgs e)
    {
        _dragKeys = e.KeyStates;
        e.Handled = true;
        var (fence, tile) = surface.HitTest(e.GetPosition(surface.Root));
        surface.HideMarkers();
        if (DropsOnto(tile, e))
        {
            e.Effects = DefaultEffect(e, tile!.Entry.Id);
            return;
        }
        if (fence is not null && fence.Tab.Kind == TabKind.Portal)
        {
            bool samePlace = _drag?.SourceFolder is { } source && string.Equals(source, fence.PortalPath, StringComparison.OrdinalIgnoreCase);
            e.Effects = samePlace ? DragDropEffects.None : DefaultEffect(e, fence.PortalPath);
            return;
        }
        if (fence is not null) fence.ShowMarker(fence.InsertIndexAt(e.GetPosition(fence)));
        e.Effects = DragIsDesktopOnly ? DragDropEffects.Move : DefaultEffect(e, ShellItems.UserDesktop);
    }

    /// <summary>
    /// True when a drop goes onto the item itself (into a folder, onto a program or the Recycle Bin). Only the middle of
    /// a tile counts, so dropping near its edges still places icons next to it.
    /// </summary>
    private bool DropsOnto(IconTile? tile, DragEventArgs e)
    {
        if (tile is null || !tile.Entry.IsDropTarget) return false;
        if (_drag is not null && _drag.Ids.Contains(tile.Entry.Id, StringComparer.OrdinalIgnoreCase)) return false;
        double x = e.GetPosition(tile).X;
        return x >= tile.ActualWidth * 0.2 && x <= tile.ActualWidth * 0.8;
    }

    /// <summary>The effect Explorer would choose: the modifier keys first, then move on the same drive and copy otherwise.</summary>
    private static DragDropEffects DefaultEffect(DragEventArgs e, string? target)
    {
        DragDropEffects wanted;
        if (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey) && e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) wanted = DragDropEffects.Link;
        else if (e.KeyStates.HasFlag(DragDropKeyStates.ControlKey)) wanted = DragDropEffects.Copy;
        else if (e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey)) wanted = DragDropEffects.Move;
        else if (e.KeyStates.HasFlag(DragDropKeyStates.AltKey)) wanted = DragDropEffects.Link;
        else
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
            string? targetRoot = target is not null && Path.IsPathFullyQualified(target) ? Path.GetPathRoot(target) : null;
            wanted = files.Length > 0 && targetRoot is not null && files.All(file => string.Equals(Path.GetPathRoot(file), targetRoot, StringComparison.OrdinalIgnoreCase))
                ? DragDropEffects.Move
                : DragDropEffects.Copy;
        }
        if (e.AllowedEffects.HasFlag(wanted)) return wanted;
        foreach (DragDropEffects effect in new[] { DragDropEffects.Move, DragDropEffects.Copy, DragDropEffects.Link })
        {
            if (e.AllowedEffects.HasFlag(effect)) return effect;
        }
        return DragDropEffects.None;
    }

    public void OnDrop(DesktopSurface surface, DragEventArgs e)
    {
        e.Handled = true;
        surface.HideMarkers();
        Point at = e.GetPosition(surface.Root);
        var (fence, tile) = surface.HitTest(at);
        string[] files = e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
        Point monitorPoint = new(at.X + surface.Origin.X, at.Y + surface.Origin.Y);

        if (DropsOnto(tile, e))
        {
            e.Effects = ForwardDrop(tile!.Entry.Id, surface, e);
            return;
        }
        if (fence is not null && fence.Tab.Kind == TabKind.Portal)
        {
            bool samePlace = _drag?.SourceFolder is { } source && string.Equals(source, fence.PortalPath, StringComparison.OrdinalIgnoreCase);
            e.Effects = samePlace ? DragDropEffects.None : ForwardDrop(fence.PortalPath!, surface, e);
            return;
        }
        if (fence is not null)
        {
            int index = fence.InsertIndexAt(e.GetPosition(fence));
            if (DragIsDesktopOnly)
            {
                Guid fenceId = fence.Fence.Id, tabId = fence.Tab.Id;
                List<string> ids = _drag!.Ids.ToList();
                e.Effects = DragDropEffects.Move;
                // Let the drag finish first; a redraw in the middle of the drop would remove the drag source.
                _ui.BeginInvoke(() => Change(() => LayoutEditor.MoveItemsToTab(_layout, ids, fenceId, tabId, index)));
                return;
            }
            for (int i = 0; i < files.Length; i++)
            {
                _pending.Add(new Pending(Path.Combine(ShellItems.UserDesktop, Path.GetFileName(files[i])), fence.Fence.Id, fence.Tab.Id, index + i, null, false));
            }
            e.Effects = ForwardDrop(ShellItems.UserDesktop, surface, e);
            return;
        }

        if (DragIsDesktopOnly)
        {
            DragContext drag = _drag!;
            MonitorInfo monitor = surface.Monitor;
            e.Effects = DragDropEffects.Move;
            _ui.BeginInvoke(() => MoveLooseTo(drag, monitor, monitorPoint));
            return;
        }
        Point topLeft = new(monitorPoint.X - Cell.Width / 2, monitorPoint.Y - Cell.Height / 3);
        for (int i = 0; i < files.Length; i++)
        {
            var placement = new IconPlacement { Monitor = surface.Monitor.Key, X = topLeft.X, Y = topLeft.Y + i * Cell.Height };
            _pending.Add(new Pending(Path.Combine(ShellItems.UserDesktop, Path.GetFileName(files[i])), null, null, 0, placement, false));
        }
        e.Effects = ForwardDrop(ShellItems.UserDesktop, surface, e);
    }

    /// <summary>Hands a drop to the shell's own drop target for a folder, a program or the Recycle Bin.</summary>
    private DragDropEffects ForwardDrop(string targetId, DesktopSurface surface, DragEventArgs e)
    {
        IDropTarget? target = ShellItems.GetDropTarget(targetId, surface.Handle);
        if (target is null || e.Data is not ComDataObject data) return DragDropEffects.None;
        try
        {
            Point screen = surface.ScreenPointOf(e);
            var point = new ShellNative.POINTL { x = (int)screen.X, y = (int)screen.Y };
            uint effect = (uint)e.AllowedEffects & 7;
            target.DragEnter(data, (uint)_dragKeys, point, ref effect);
            effect = (uint)e.AllowedEffects & 7;
            if (target.Drop(data, (uint)e.KeyStates, point, ref effect) < 0) return DragDropEffects.None;
            Restart(_refreshTimer);
            return (DragDropEffects)effect;
        }
        catch (Exception ex)
        {
            Log.Write($"Dropping on {targetId} failed: {ex.Message}");
            return DragDropEffects.None;
        }
        finally
        {
            ShellNative.Release(target);
        }
    }

    /// <summary>Moves loose desktop icons to a drop point, keeping their arrangement among themselves.</summary>
    private void MoveLooseTo(DragContext drag, MonitorInfo monitor, Point dropPoint)
    {
        Size cell = Cell;
        Point anchorNew = new(dropPoint.X - drag.Grab.X - 2, dropPoint.Y - drag.Grab.Y - 2);
        bool keepShape = drag.Loose.Count == drag.Ids.Count && drag.Loose.TryGetValue(drag.Anchor, out IconPlacement? anchorOld)
            && drag.Loose.Values.All(p => MonitorSetup.Resolve(_monitors, p.Monitor).Key == MonitorSetup.Resolve(_monitors, anchorOld!.Monitor).Key);
        var moving = new HashSet<string>(drag.Ids, StringComparer.OrdinalIgnoreCase);
        var placed = new List<RectD>();
        var placements = new Dictionary<string, IconPlacement>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (string id in drag.Ids)
        {
            double x, y;
            if (keepShape)
            {
                IconPlacement old = drag.Loose[id];
                IconPlacement anchor = drag.Loose[drag.Anchor];
                x = anchorNew.X + old.X - anchor.X;
                y = anchorNew.Y + old.Y - anchor.Y;
            }
            else
            {
                x = anchorNew.X;
                y = anchorNew.Y + index * cell.Height;
            }
            index++;
            IconPlacement placement = FreeCellNear(monitor, x, y, moving, placed);
            placed.Add(new RectD(placement.X, placement.Y, cell.Width, cell.Height));
            placements[id] = placement;
        }
        Change(() => LayoutEditor.MakeLoose(_layout, Current, placements));
    }

    /// <summary>The grid cell nearest to a point that no fence, other icon or already placed icon uses.</summary>
    private IconPlacement FreeCellNear(MonitorInfo monitor, double x, double y, ISet<string> ignore, List<RectD> alsoTaken)
    {
        if (!_layout.Settings.SnapToGrid) return new IconPlacement { Monitor = monitor.Key, X = x, Y = y };
        Size cell = Cell;
        RectD area = IconArea(monitor);
        var taken = TakenOn(monitor, ignore);
        taken.AddRange(alsoTaken);
        var (startX, startY) = Snapping.SnapToGrid(x, y, area, cell.Width, cell.Height);
        int columns = Math.Max(1, (int)(area.Width / cell.Width));
        int rows = Math.Max(1, (int)(area.Height / cell.Height));
        int startColumn = (int)Math.Round((startX - area.X) / cell.Width);
        int startRow = (int)Math.Round((startY - area.Y) / cell.Height);
        for (int distance = 0; distance < Math.Max(columns, rows); distance++)
        {
            foreach (var (column, row) in Ring(startColumn, startRow, distance))
            {
                if (column < 0 || row < 0 || column >= columns || row >= rows) continue;
                var candidate = new RectD(area.X + column * cell.Width, area.Y + row * cell.Height, cell.Width, cell.Height);
                var inner = new RectD(candidate.X + cell.Width * 0.25, candidate.Y + cell.Height * 0.25, cell.Width * 0.5, cell.Height * 0.5);
                if (!taken.Any(rect => rect.IntersectsWith(inner))) return new IconPlacement { Monitor = monitor.Key, X = candidate.X, Y = candidate.Y };
            }
        }
        return new IconPlacement { Monitor = monitor.Key, X = startX, Y = startY };
    }

    /// <summary>Grid cells at a distance from a cell, nearest rows first, so a drop prefers the same column.</summary>
    private static IEnumerable<(int Column, int Row)> Ring(int column, int row, int distance)
    {
        if (distance == 0)
        {
            yield return (column, row);
            yield break;
        }
        var cells = new List<(int, int)>();
        for (int dx = -distance; dx <= distance; dx++)
        {
            for (int dy = -distance; dy <= distance; dy++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == distance) cells.Add((column + dx, row + dy));
            }
        }
        foreach (var cell in cells.OrderBy(c => Math.Abs(c.Item1 - column) * 2 + Math.Abs(c.Item2 - row))) yield return cell;
    }

    // ---------------------------------------------------------------- fences

    public void CommitFenceRect(Fence fence, DesktopSurface surface, RectD rect, Point? screenPixels)
    {
        MonitorInfo target = surface.Monitor;
        if (screenPixels is { } point && MonitorAt(point) is { } other && other.Key != target.Key)
        {
            // Dropped on another monitor: keep the fence under the cursor there.
            double pixelX = target.Left + rect.X * target.Scale;
            double pixelY = target.Top + rect.Y * target.Scale;
            rect = rect with { X = (pixelX - other.Left) / other.Scale, Y = (pixelY - other.Top) / other.Scale };
            if (!other.WorkAreaDip.Contains(rect.X + 20, rect.Y + 10))
            {
                rect = rect with { X = (point.X - other.Left) / other.Scale - rect.Width / 2, Y = (point.Y - other.Top) / other.Scale - FenceView.HeaderHeight / 2 };
            }
            target = other;
        }
        Change(() =>
        {
            if (!Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) return;
            var moved = new FencePlacement { Monitor = target.Key, X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height, RolledUp = placement.RolledUp };
            Current.Fences[fence.Id] = MonitorSetup.ClampFence(moved, target);
        });
    }

    public void SetActiveTab(Fence fence, int index) => Change(() =>
    {
        if (LayoutEditor.FindFence(_layout, fence.Id) is { } current) current.ActiveTab = Math.Clamp(index, 0, current.Tabs.Count - 1);
    }, undoable: false);

    public void ToggleRoll(Fence fence) => Change(() =>
    {
        if (Current.Fences.TryGetValue(fence.Id, out FencePlacement? placement)) placement.RolledUp = !placement.RolledUp;
    });

    public void RenameTab(Fence fence, FenceTab tab, string title) => Change(() =>
    {
        FenceTab? current = LayoutEditor.FindFence(_layout, fence.Id)?.Tabs.FirstOrDefault(t => t.Id == tab.Id);
        if (current is not null) current.Title = title;
    });

    private void EditFence(Fence fence, Action<Fence> edit) => Change(() =>
    {
        if (LayoutEditor.FindFence(_layout, fence.Id) is { } current) edit(current);
    });

    private void NewFenceAt(MonitorInfo monitor, Point? monitorPoint)
    {
        Guid created = Guid.Empty;
        Change(() =>
        {
            FencePlacement placement = monitorPoint is { } at
                ? MonitorSetup.ClampFence(new FencePlacement { Monitor = monitor.Key, X = at.X - 20, Y = at.Y - 10, Width = 320, Height = 220 }, monitor)
                : NewFencePlacement(monitor, 320, 220);
            created = LayoutEditor.AddFence(_layout, Loc.DefaultFenceTitle, Current, placement).Id;
            _editTitleAfterRender = created;
        });
    }

    private void NewPortalAt(MonitorInfo monitor, Point? monitorPoint)
    {
        string? folder = ChooseFolder();
        if (folder is null) return;
        Change(() =>
        {
            FencePlacement placement = monitorPoint is { } at
                ? MonitorSetup.ClampFence(new FencePlacement { Monitor = monitor.Key, X = at.X - 20, Y = at.Y - 10, Width = 360, Height = 260 }, monitor)
                : NewFencePlacement(monitor, 360, 260);
            Fence fence = LayoutEditor.AddFence(_layout, FolderTitle(folder), Current, placement);
            fence.Tabs[0].Kind = TabKind.Portal;
            fence.Tabs[0].FolderPath = folder;
        });
    }

    private static string FolderTitle(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } name ? name : folder;

    private static string? ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Loc.ChoosePortalFolder };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private void RemoveFence(Fence fence)
    {
        Change(() =>
        {
            FencePlacement? placement = Current.Fences.GetValueOrDefault(fence.Id);
            IReadOnlyList<string> freed = LayoutEditor.RemoveFence(_layout, fence.Id);
            if (placement is null) return;
            // The freed icons take the fence's place on the desktop, in a grid inside its former rectangle.
            MonitorInfo monitor = MonitorSetup.Resolve(_monitors, placement.Monitor);
            Size cell = Cell;
            int columns = Math.Max(1, (int)(placement.Width / cell.Width));
            int rows = Math.Max(1, (int)(placement.Height / cell.Height));
            var placements = new Dictionary<string, IconPlacement>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, index) in freed.Where(_desktop.ContainsKey).Select((id, index) => (id, index)))
            {
                if (index >= columns * rows) break;
                placements[id] = new IconPlacement { Monitor = monitor.Key, X = placement.X + index / rows * cell.Width, Y = placement.Y + index % rows * cell.Height };
            }
            LayoutEditor.MakeLoose(_layout, Current, placements);
        });
    }

    public void ShowFenceMenu(FenceView view, Point screen)
    {
        Fence fence = view.Fence;
        FenceTab tab = view.Tab;
        FencePlacement placement = view.Placement;
        using var menu = new NativeMenu();
        menu.Add(Loc.Rename, view.BeginTitleEdit);
        menu.Add(Loc.AddTab, () => EditFence(fence, current =>
        {
            current.Tabs.Add(new FenceTab { Title = Loc.DefaultFenceTitle });
            current.ActiveTab = current.Tabs.Count - 1;
            _editTitleAfterRender = current.Id;
        }));
        menu.Add(Loc.AddPortalTab, () =>
        {
            if (ChooseFolder() is not { } folder) return;
            EditFence(fence, current =>
            {
                current.Tabs.Add(new FenceTab { Title = FolderTitle(folder), Kind = TabKind.Portal, FolderPath = folder });
                current.ActiveTab = current.Tabs.Count - 1;
            });
        });
        if (fence.Tabs.Count > 1)
        {
            menu.Add(Loc.DetachTab, () => Change(() => LayoutEditor.DetachTab(_layout, fence.Id, tab.Id)));
            menu.Add(Loc.RemoveTab, () => Change(() => LayoutEditor.RemoveTab(_layout, fence.Id, tab.Id)));
        }
        menu.AddSeparator();

        NativeMenu colors = menu.AddSubmenu(Loc.Color);
        foreach (var color in FencePalette.Colors)
        {
            colors.Add(Loc.ColorName(color), () => EditFence(fence, current => current.Color = color.Color), isChecked: string.Equals(fence.Color, color.Color, StringComparison.OrdinalIgnoreCase));
        }
        NativeMenu opacity = menu.AddSubmenu(Loc.Opacity);
        foreach (double value in new[] { 0.25, 0.4, 0.55, 0.7, 0.85, 1.0 })
        {
            opacity.Add($"{value * 100:0} %", () => EditFence(fence, current => current.Opacity = value), isChecked: Math.Abs(fence.Opacity - value) < 0.01);
        }
        NativeMenu sizes = menu.AddSubmenu(Loc.IconSize);
        foreach (var (size, name) in new[] { (0, Loc.IconSizeDefault), (32, Loc.Small), (48, Loc.Medium), (64, Loc.Large), (96, Loc.ExtraLarge) })
        {
            sizes.Add(name, () => EditFence(fence, current => current.IconSize = size), isChecked: fence.IconSize == size);
        }
        NativeMenu sort = menu.AddSubmenu(Loc.SortBy);
        foreach (var (order, name) in new[] { (ItemOrder.Name, Loc.ByName), (ItemOrder.Type, Loc.ByType), (ItemOrder.Modified, Loc.ByModified) })
        {
            if (tab.Kind == TabKind.Portal)
            {
                sort.Add(name, () => EditFence(fence, current => current.Tabs.First(t => t.Id == tab.Id).Order = order), isChecked: tab.Order == order || (order == ItemOrder.Name && tab.Order == ItemOrder.Manual));
            }
            else
            {
                sort.Add(name, () => EditFence(fence, current =>
                {
                    FenceTab target = current.Tabs.First(t => t.Id == tab.Id);
                    LayoutEditor.SortTab(target, _desktop.ToDictionary(pair => pair.Key, pair => pair.Value.ToItem(), StringComparer.OrdinalIgnoreCase), order, NameComparer);
                }));
            }
        }
        menu.AddSeparator();
        menu.Add(placement.RolledUp ? Loc.RollDown : Loc.RollUp, () => ToggleRoll(fence));
        menu.Add(Loc.ExpandOnHover, () => EditFence(fence, current => current.ExpandOnHover = !current.ExpandOnHover), isChecked: fence.ExpandOnHover);
        menu.Add(Loc.KeepVisible, () => EditFence(fence, current => current.KeepVisibleOnQuickHide = !current.KeepVisibleOnQuickHide), isChecked: fence.KeepVisibleOnQuickHide);
        List<Fence> others = _layout.Fences.Where(other => other.Id != fence.Id).ToList();
        if (others.Count > 0)
        {
            NativeMenu merge = menu.AddSubmenu(Loc.AddAsTabTo);
            foreach (Fence other in others) merge.Add(TitleOf(other, other.CurrentTab), () => Change(() => LayoutEditor.MergeFences(_layout, fence.Id, other.Id)));
        }
        if (_monitors.Count > 1)
        {
            NativeMenu monitors = menu.AddSubmenu(Loc.MoveToMonitor);
            List<MonitorInfo> ordered = _monitors.OrderBy(m => m.Left).ThenBy(m => m.Top).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                MonitorInfo monitor = ordered[i];
                bool here = MonitorSetup.Resolve(_monitors, placement.Monitor).Key == monitor.Key;
                monitors.Add(Loc.MonitorName(i + 1, monitor.Primary), () => Change(() =>
                {
                    Current.Fences[fence.Id] = NewFencePlacement(monitor, placement.Width, placement.Height);
                }), isChecked: here, enabled: !here);
            }
        }
        if (view.PortalPath is { } portalPath)
        {
            menu.AddSeparator();
            menu.Add(Loc.OpenFolder, () => ShellItems.Open(portalPath, HandleOf(view)));
            menu.Add(Loc.ChooseFolder, () =>
            {
                if (ChooseFolder() is not { } folder) return;
                _portalBrowse.Remove(tab.Id);
                EditFence(fence, current =>
                {
                    FenceTab target = current.Tabs.First(t => t.Id == tab.Id);
                    target.FolderPath = folder;
                    target.Title = FolderTitle(folder);
                });
            });
        }
        menu.AddSeparator();
        menu.Add(Loc.RemoveFence, () => RemoveFence(fence));
        menu.ShowAndRun(HandleOf(view), (int)screen.X, (int)screen.Y);
    }

    private IntPtr HandleOf(FenceView view) =>
        _surfaces.Values.FirstOrDefault(surface => surface.Fences.Contains(view))?.Handle ?? _messageWindow!.Handle;

    // ---------------------------------------------------------------- desktop and tray menus

    public void ShowDesktopMenu(DesktopSurface surface, Point monitorPoint, Point screen)
    {
        MonitorInfo monitor = surface.Monitor;
        ShellMenus.ShowBackgroundMenu(surface.Handle, (int)screen.X, (int)screen.Y, menu =>
        {
            menu.Add(Loc.NewFence, () => NewFenceAt(monitor, monitorPoint));
            menu.Add(Loc.NewPortal, () => NewPortalAt(monitor, monitorPoint));
            menu.AddSeparator();
            AddCommonItems(menu);
        }, () =>
        {
            // "New" and "Paste" from the shell's part: the new item appears where the menu was opened.
            var placement = new IconPlacement { Monitor = monitor.Key, X = monitorPoint.X - Cell.Width / 2, Y = monitorPoint.Y - Cell.Height / 3 };
            _pending.Add(new Pending(null, null, null, 0, placement, true));
        });
    }

    private void ShowTrayMenu()
    {
        if (_messageWindow is null) return;
        Win32.GetCursorPos(out Win32.POINT point);
        using var menu = new NativeMenu();
        MonitorInfo primary = MonitorSetup.PrimaryOf(_monitors);
        menu.Add(Loc.DefaultFenceTitle, () => NewFenceAt(primary, null));
        menu.AddSeparator();
        AddCommonItems(menu);
        menu.AddSeparator();
        menu.Add(Loc.Exit, Exit);
        menu.ShowAndRun(_messageWindow.Handle, point.X, point.Y);
    }

    private void AddCommonItems(NativeMenu menu)
    {
        menu.Add(Loc.OrganizeDesktop, OrganizeDesktop);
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
        menu.Add(_quickHidden ? Loc.ShowAll : Loc.HideAll, ToggleQuickHide);
        menu.Add(Loc.Settings, ShowSettings);
    }

    private List<DesktopItem> LooseItems()
    {
        HashSet<string> inFences = InFences();
        return _desktop.Values.Where(entry => !inFences.Contains(entry.Id)).Select(entry => entry.ToItem()).ToList();
    }

    private void OrganizeDesktop()
    {
        Change(() =>
        {
            List<DesktopItem> loose = LooseItems();
            IReadOnlyList<Fence> created = StarterFences.Create(_layout, loose, Loc.StarterTitle, DateTime.Now);
            MonitorInfo primary = MonitorSetup.PrimaryOf(_monitors);
            Size cell = Cell;
            foreach (Fence fence in created)
            {
                int count = fence.Tabs[0].Items.Count;
                double width = 4 * cell.Width + 16;
                double height = Math.Clamp(FenceView.HeaderHeight + Math.Ceiling(count / 4.0) * cell.Height + 14, 140, 420);
                Current.Fences[fence.Id] = NewFencePlacement(primary, width, height);
            }
            // Tidy the icons that stay loose into the first columns.
            var stay = new HashSet<string>(LooseItems().Select(item => item.Id), StringComparer.OrdinalIgnoreCase);
            foreach (string id in stay) Current.Icons.Remove(id);
        });
    }

    private void SortLoose() => Change(() => LayoutEditor.SortLooseItems(_layout, LooseItems(), DateTime.Now));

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
        var window = new RulesWindow(_layout, (rules, applyToNew) => Change(() =>
        {
            _layout.Rules = rules;
            _layout.Settings.ApplyRulesToNewItems = applyToNew;
        }), SortLoose);
        window.Show();
        window.Activate();
    }

    private void ShowSettings()
    {
        var window = new SettingsWindow(_layout.Settings, settings => Change(() =>
        {
            _layout.Settings = settings;
            Icons.Clear();
        }));
        window.Show();
        window.Activate();
    }

    // ---------------------------------------------------------------- helper types

    private sealed record DragContext(IReadOnlyList<string> Ids, string Anchor, Point Grab, string? SourceFolder, Dictionary<string, IconPlacement> Loose);

    /// <summary>
    /// Where an item that is about to appear on the desktop goes: a fence position or a loose spot. A null id stands for
    /// the next new item of any name, used after the shell's "New" and "Paste" commands.
    /// </summary>
    private sealed record Pending(string? Id, Guid? FenceId, Guid? TabId, int Index, IconPlacement? Loose, bool BeginRename)
    {
        public DateTime Expires { get; } = DateTime.Now.AddSeconds(30);
    }

    private sealed class PortalState(string path) : IDisposable
    {
        public string Path { get; } = path;
        public List<ShellEntry>? Entries { get; set; }
        public bool Loading { get; set; }
        public bool LoadAgain { get; set; }
        public bool Failed { get; set; }
        public FileSystemWatcher? Watcher { get; set; }

        public void Dispose() => Watcher?.Dispose();
    }
}
