using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NaxFolders.Native;

namespace NaxFolders.Shell;

/// <summary>
/// Connects Nax-Folders with its module inside Explorer: publishes the fences through an anonymous shared memory section,
/// hands the handle and a per-attachment token to the module over a current-user named pipe, and verifies every message
/// that comes back.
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
    private readonly uint _attachMessage = Win32.RegisterWindowMessage(ShellProtocol.AttachMessage);
    private readonly string _channel = $"{Environment.ProcessId:X8}{Guid.NewGuid():N}";
    private readonly DispatcherTimer _attachTimeout;
    private ShellAttachment? _attachment;
    private static ShellAttachment? _active;
    private IntPtr _hook;
    private IntPtr _loadedModule;
    private uint _sequence;

    public bool IsAttached { get; private set; }

    internal bool RequestSnapshot(int request)
    {
        var attachment = _attachment;
        return IsAttached && attachment is not null &&
            Win32.PostMessage(attachment.List, (int)_snapshotMessage, new IntPtr(attachment.Token), new IntPtr(request));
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
        _mapping = MemoryMappedFile.CreateNew(null, ShellProtocol.StateSize);
        _view = _mapping.CreateViewAccessor(0, ShellProtocol.StateSize);
        _attachTimeout = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromSeconds(5) };
        _attachTimeout.Tick += (_, _) =>
        {
            _attachTimeout.Stop();
            if (IsAttached) return;
            RemoveHook();
            ClearAttachment();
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
            OwnerCount = owners is null ? 0 : Math.Min(owners.Count, ShellProtocol.MaxOwners),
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
        if (IsAttached && _attachment is { } attachment)
            Win32.PostMessage(attachment.List, (int)_stateMessage, new IntPtr(attachment.Token), IntPtr.Zero);
        return state.Sequence;
    }

    internal SharedState ReadPublishedState()
    {
        var bytes = new byte[ShellProtocol.StateSize];
        _view.ReadArray(0, bytes, 0, bytes.Length);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { return Marshal.PtrToStructure<SharedState>(pinned.AddrOfPinnedObject()); }
        finally { pinned.Free(); }
    }

    internal IntPtr Send(uint message, int operation, IntPtr parameter, uint timeout, out IntPtr reply, bool packed = false)
        => Send(_attachment, message, operation, parameter, timeout, out reply, packed);

    internal static ShellAttachment? ActiveAttachment => Volatile.Read(ref _active);

    internal static IntPtr Send(ShellAttachment? attachment, uint message, int operation, IntPtr parameter,
        uint timeout, out IntPtr reply, bool packed = false)
    {
        reply = IntPtr.Zero;
        if (attachment is null) return IntPtr.Zero;
        long token = packed ? (attachment.Token & ~0xFFFFL) | (ushort)operation : attachment.Token;
        return SendMessageTimeout(attachment.List, message, new IntPtr(token), parameter, 2, timeout, out reply);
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
        uint thread = GetWindowThreadProcessId(list, out uint explorerPid);
        if (thread == 0 || GetWindowThreadProcessId(GetShellWindow(), out uint shellPid) == 0 || explorerPid != shellPid)
        {
            AttachFailed?.Invoke("The desktop icon list does not belong to the Windows shell.");
            return false;
        }
        ClearAttachment();
        ShellAttachment attachment;
        try { _attachment = attachment = new ShellAttachment(modulePath, _channel, list, explorerPid); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AttachFailed?.Invoke(ex.Message);
            return false;
        }
        _loadedModule = LoadLibraryEx(attachment.Module, IntPtr.Zero, 0x00000800 /* LOAD_LIBRARY_SEARCH_SYSTEM32 */);
        IntPtr proc = _loadedModule == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(_loadedModule, ShellProtocol.HookProcName);
        if (proc == IntPtr.Zero)
        {
            AttachFailed?.Invoke($"The module {attachment.Module} could not be loaded (error {Marshal.GetLastWin32Error()}).");
            RemoveHook();
            ClearAttachment();
            return false;
        }
        _hook = SetWindowsHookEx(WH_GETMESSAGE, proc, _loadedModule, thread);
        if (_hook == IntPtr.Zero)
        {
            AttachFailed?.Invoke($"The hook into Explorer failed (error {Marshal.GetLastWin32Error()}).");
            RemoveHook();
            ClearAttachment();
            return false;
        }
        _ = attachment.ServeAsync(_mapping, _controllerWindow);
        Win32.PostMessage(list, (int)_attachMessage, IntPtr.Zero, IntPtr.Zero);
        _attachTimeout.Start();
        return true;
    }

    /// <summary>Asks the module to give every icon back and stop. Safe to call when it is not attached.</summary>
    public void Detach()
    {
        if (IsAttached) Send(_detachMessage, 0, IntPtr.Zero, 3000, out _);
        Reset();
    }

    /// <summary>Handles WM_COPYDATA from the module; returns true when the message was one of the module's events.</summary>
    public bool TryHandleMessage(int message, IntPtr wParam, IntPtr lParam)
    {
        var attachment = _attachment;
        if (attachment is null) return false;
        if (message == (int)_dragMessage)
        {
            long tag = wParam.ToInt64();
            int operation = (ushort)tag;
            if (!IsAttached || (tag & ~0xFFFFL) != (attachment.Token & ~0xFFFFL) ||
                operation is not (ShellProtocol.DragEnded or ShellProtocol.DragBegan)) return false;
            var kind = operation == ShellProtocol.DragEnded ? ShellEventKind.IconsDragged : ShellEventKind.DragStarted;
            // The module instance and the drag's number travel in lParam; the positions of the dragged icons are not known.
            long tagged = (long)lParam;
            var dragEvent = new ShellEvent { Kind = kind, Fence = 1, Left = (int)(tagged & 0xFFFFFFFF), Top = (int)((tagged >> 32) & 0xFFFFFFFF) };
            _ui.BeginInvoke(() => Dispatch(attachment, dragEvent, []));
            return true;
        }
        if (message != WM_COPYDATA || lParam == IntPtr.Zero || wParam != attachment.List ||
            GetWindowThreadProcessId(wParam, out uint sender) == 0 || sender != attachment.ExplorerPid) return false;
        var data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        int header = Marshal.SizeOf<ShellEvent>();
        if (data.dwData.ToInt64() != attachment.Token || data.cbData < header ||
            data.cbData > header + ShellProtocol.MaxDraggedPoints * 8 || (data.cbData - header) % 8 != 0 || data.lpData == IntPtr.Zero) return false;
        ShellEvent shellEvent = Marshal.PtrToStructure<ShellEvent>(data.lpData);
        if (!Enum.IsDefined(shellEvent.Kind)) return false;
        int count = (data.cbData - header) / 8;
        var points = new (int X, int Y)[count];
        for (int index = 0; index < count; index++)
        {
            IntPtr point = data.lpData + header + index * 8;
            points[index] = (Marshal.ReadInt32(point), Marshal.ReadInt32(point + 4));
        }
        // Return at once: the module's thread waits for this message, and the handlers call back into Explorer.
        _ui.BeginInvoke(() => Dispatch(attachment, shellEvent, points));
        return true;
    }

    private void Dispatch(ShellAttachment attachment, ShellEvent shellEvent, IReadOnlyList<(int X, int Y)> points)
    {
        if (_attachment != attachment) return;
        if (shellEvent.Kind == ShellEventKind.Attached)
        {
            IsAttached = true;
            Volatile.Write(ref _active, attachment);
            _attachTimeout.Stop();
            RemoveHook();
        }
        else if (shellEvent.Kind == ShellEventKind.Detached)
        {
            Reset();
        }
        else if (!IsAttached) return;
        EventReceived?.Invoke(shellEvent, points);
    }

    /// <summary>Called after Explorer restarted: the new Explorer has no module yet.</summary>
    public void Reset()
    {
        IsAttached = false;
        _attachTimeout.Stop();
        RemoveHook();
        ClearAttachment();
    }

    private void ClearAttachment()
    {
        if (_attachment is not { } attachment) return;
        _attachment = null;
        Interlocked.CompareExchange(ref _active, null, attachment);
        attachment.Dispose();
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
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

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
