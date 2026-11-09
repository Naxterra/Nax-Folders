using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Threading;
using NaxFolders.Native;
using NaxFolders.Services;

namespace NaxFolders.Shell;

/// <summary>
/// Connects Nax-Folders with its module inside Explorer: publishes the fences through shared memory, loads the module into
/// the Explorer thread that owns the desktop icons, and turns the module's WM_COPYDATA messages into events.
/// </summary>
internal sealed record ShellGrid(int OriginX, int OriginY, int CellWidth, int CellHeight, int Padding, int AnchorInset = 0, bool AlignToGrid = true);

internal sealed class ExplorerBridge : IDisposable
{
    private const int WH_GETMESSAGE = 3;
    private const int WM_COPYDATA = 0x004A;

    private readonly Dispatcher _ui;
    private readonly IntPtr _controllerWindow;
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly uint _stateMessage = Win32.RegisterWindowMessage(ShellProtocol.StateChangedMessage);
    private readonly uint _detachMessage = Win32.RegisterWindowMessage(ShellProtocol.DetachMessage);
    private readonly uint _dragMessage = Win32.RegisterWindowMessage(ShellProtocol.DragMessage);
    private readonly uint _snapshotMessage = Win32.RegisterWindowMessage(ShellProtocol.SnapshotMessage);
    private readonly DispatcherTimer _attachTimeout;
    private IntPtr _hook;
    private IntPtr _loadedModule;
    private uint _sequence;

    public bool IsAttached { get; private set; }
    internal bool RequestSnapshot(int request)
    {
        IntPtr list = ExplorerWindows.FindIconList();
        return IsAttached && list != IntPtr.Zero && Win32.PostMessage(list, (int)_snapshotMessage, new IntPtr(Environment.ProcessId), new IntPtr(request));
    }

    /// <summary>Raised on the UI thread for every message from the module, with the positions that follow some events.</summary>
    public event Action<ShellEvent, IReadOnlyList<(int X, int Y)>>? EventReceived;

    /// <summary>Raised when the module could not attach within a few seconds.</summary>
    public event Action<string>? AttachFailed;

    public ExplorerBridge(Dispatcher ui, IntPtr controllerWindow)
    {
        if (Marshal.SizeOf<SharedState>() != ShellProtocol.StateSize)
            throw new InvalidOperationException($"The shared state has {Marshal.SizeOf<SharedState>()} bytes, the module expects {ShellProtocol.StateSize}.");
        _ui = ui;
        _controllerWindow = controllerWindow;
        _mapping = MemoryMappedFile.CreateOrOpen(ShellProtocol.StateMappingName, ShellProtocol.StateSize);
        _view = _mapping.CreateViewAccessor(0, ShellProtocol.StateSize);
        _attachTimeout = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromSeconds(5) };
        _attachTimeout.Tick += (_, _) =>
        {
            _attachTimeout.Stop();
            if (IsAttached) return;
            RemoveHook();
            AttachFailed?.Invoke("The module did not attach to Explorer within five seconds.");
        };
    }

    /// <summary>Writes the fences for the module and tells it to repaint. Returns the publication's sequence number.</summary>
    public uint Publish(int headerHeight, int fontHeight, bool hiddenAll, IReadOnlyList<SharedFence> fences, ShellGrid? grid, int presentationOpacity = 255, bool diagnosticMode = false, IReadOnlyList<SharedOwner>? owners = null)
    {
        var state = new SharedState
        {
            Magic = ShellProtocol.StateMagic,
            Version = ShellProtocol.StateVersion,
            // Zero marks a publication that is being written, so the number never wraps to it.
            Sequence = _sequence = _sequence == uint.MaxValue ? 1 : _sequence + 1,
            ControllerProcessId = (uint)Environment.ProcessId,
            ControllerWindow = (long)_controllerWindow,
            HiddenAll = hiddenAll ? 1 : 0,
            PresentationOpacity = Math.Clamp(presentationOpacity, 0, 255),
            DiagnosticMode = diagnosticMode ? 1 : 0,
            HeaderHeight = headerHeight,
            FontHeight = fontHeight,
            AlignToGrid = grid is { AlignToGrid: true } ? 1 : 0,
            GridOriginX = grid?.OriginX ?? 0,
            GridOriginY = grid?.OriginY ?? 0,
            CellWidth = grid?.CellWidth ?? 0,
            CellHeight = grid?.CellHeight ?? 0,
            Padding = grid?.Padding ?? 0,
            AnchorInset = grid?.AnchorInset ?? 0,
            Count = Math.Min(fences.Count, ShellProtocol.MaxFences),
            Fences = new SharedFence[ShellProtocol.MaxFences],
            OwnerCount = owners is { Count: <= ShellProtocol.MaxOwners } ? owners.Count : 0,
            Owners = new SharedOwner[ShellProtocol.MaxOwners],
        };
        for (int index = 0; index < state.Fences.Length; index++) state.Fences[index] = index < state.Count ? fences[index] : new SharedFence { Title = "" };
        for (int index = 0; index < state.OwnerCount; index++) state.Owners[index] = owners![index];
        byte[] bytes = new byte[ShellProtocol.StateSize];
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.StructureToPtr(state, buffer, fDeleteOld: false);
            Marshal.Copy(buffer, bytes, 0, bytes.Length);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        // The module copies the state only when Sequence is the same, and not zero, before and after copying. Writing zero
        // first and the real number last keeps it from taking a half-written publication.
        BitConverter.TryWriteBytes(bytes.AsSpan(ShellProtocol.SequenceOffset), 0u);
        _view.Write(ShellProtocol.SequenceOffset, 0u);
        Thread.MemoryBarrier();
        _view.WriteArray(0, bytes, 0, bytes.Length);
        Thread.MemoryBarrier();
        _view.Write(ShellProtocol.SequenceOffset, state.Sequence);
        _view.Flush();
        IntPtr list = ExplorerWindows.FindIconList();
        if (list != IntPtr.Zero && IsAttached) Win32.PostMessage(list, (int)_stateMessage, IntPtr.Zero, IntPtr.Zero);
        return state.Sequence;
    }

    /// <summary>
    /// Loads the module into the Explorer thread that owns the desktop icons. The module pins itself, so the hook is only
    /// needed until it reports that it attached. Publish the state first: the module refuses to attach without it.
    /// </summary>
    public bool Attach(string modulePath)
    {
        if (IsAttached || _hook != IntPtr.Zero) return true;
        IntPtr list = ExplorerWindows.FindIconList();
        if (list == IntPtr.Zero)
        {
            AttachFailed?.Invoke("Explorer's desktop icon list was not found.");
            return false;
        }
        uint thread = GetWindowThreadProcessId(list, out _);
        string copy = StagedCopy(modulePath);
        _loadedModule = LoadLibrary(copy);
        IntPtr proc = _loadedModule == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(_loadedModule, ShellProtocol.HookProcName);
        if (proc == IntPtr.Zero)
        {
            AttachFailed?.Invoke($"The module {copy} could not be loaded (error {Marshal.GetLastWin32Error()}).");
            RemoveHook();
            return false;
        }
        _hook = SetWindowsHookEx(WH_GETMESSAGE, proc, _loadedModule, thread);
        if (_hook == IntPtr.Zero)
        {
            AttachFailed?.Invoke($"The hook into Explorer failed (error {Marshal.GetLastWin32Error()}).");
            RemoveHook();
            return false;
        }
        Win32.PostMessage(list, Win32.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        _attachTimeout.Start();
        return true;
    }

    /// <summary>
    /// Explorer keeps a loaded module until it restarts, which would lock the file against updates. The module is
    /// therefore loaded from a copy named after its content, so a new version gets a new file.
    /// </summary>
    private static string StagedCopy(string modulePath)
    {
        string folder = Path.Combine(Log.DataFolder, "shell");
        Directory.CreateDirectory(folder);
        string hash = HashOf(modulePath);
        string copy = Path.Combine(folder, $"NaxFolders.Shell-{hash}.dll");
        // A copy cut short by a crash or a full disk would fail to load on every start. An existing copy is used only when
        // its content matches, and a new one is written under a temporary name and renamed once complete. A damaged copy
        // never loaded into Explorer, so nothing holds it open.
        if (!File.Exists(copy) || HashOf(copy) != hash)
        {
            string temporary = copy + ".tmp";
            File.Copy(modulePath, temporary, overwrite: true);
            File.Move(temporary, copy, overwrite: true);
        }
        foreach (string old in Directory.GetFiles(folder, "NaxFolders.Shell-*.dll"))
        {
            if (string.Equals(old, copy, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still loaded in Explorer; removed after the next Explorer restart.
            }
        }
        return copy;
    }

    private static string HashOf(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))[..16];

    /// <summary>Asks the module to give every icon back and stop. Safe to call when it is not attached.</summary>
    public void Detach()
    {
        IntPtr list = ExplorerWindows.FindIconList();
        if (list != IntPtr.Zero && IsAttached) SendMessageTimeout(list, _detachMessage, IntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 3000, out _);
        IsAttached = false;
        RemoveHook();
    }

    /// <summary>Handles WM_COPYDATA from the module; returns true when the message was one of the module's events.</summary>
    public bool TryHandleMessage(int message, IntPtr wParam, IntPtr lParam)
    {
        if (message == (int)_dragMessage)
        {
            var kind = (int)wParam == ShellProtocol.DragEnded ? ShellEventKind.IconsDragged : ShellEventKind.DragStarted;
            // The module instance and the drag's number travel in lParam; the positions of the dragged icons are not known.
            long tagged = (long)lParam;
            var dragEvent = new ShellEvent { Kind = kind, Fence = 1, Left = (int)(tagged & 0xFFFFFFFF), Top = (int)((tagged >> 32) & 0xFFFFFFFF) };
            _ui.BeginInvoke(() => Dispatch(dragEvent, []));
            return true;
        }
        if (message != WM_COPYDATA || lParam == IntPtr.Zero) return false;
        var data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        int header = Marshal.SizeOf<ShellEvent>();
        if (data.cbData < header || (data.cbData - header) % 8 != 0 || data.lpData == IntPtr.Zero) return false;
        ShellEvent shellEvent = Marshal.PtrToStructure<ShellEvent>(data.lpData);
        int count = Math.Min((data.cbData - header) / 8, ShellProtocol.MaxDraggedPoints);
        var points = new (int X, int Y)[count];
        for (int index = 0; index < count; index++)
        {
            IntPtr point = data.lpData + header + index * 8;
            points[index] = (Marshal.ReadInt32(point), Marshal.ReadInt32(point + 4));
        }
        // Return at once: the module's thread waits for this message, and the handlers call back into Explorer.
        _ui.BeginInvoke(() => Dispatch(shellEvent, points));
        return true;
    }

    private void Dispatch(ShellEvent shellEvent, IReadOnlyList<(int X, int Y)> points)
    {
        if (shellEvent.Kind == ShellEventKind.Attached)
        {
            IsAttached = true;
            _attachTimeout.Stop();
            RemoveHook();
        }
        else if (shellEvent.Kind == ShellEventKind.Detached)
        {
            IsAttached = false;
        }
        EventReceived?.Invoke(shellEvent, points);
    }

    /// <summary>Called after Explorer restarted: the new Explorer has no module yet.</summary>
    public void Reset()
    {
        IsAttached = false;
        RemoveHook();
    }

    private void RemoveHook()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        if (_loadedModule != IntPtr.Zero) FreeLibrary(_loadedModule);
        _loadedModule = IntPtr.Zero;
    }

    public void Dispose()
    {
        Detach();
        _view.Dispose();
        _mapping.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, IntPtr proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
