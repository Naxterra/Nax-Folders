using System.Runtime.InteropServices;

namespace NaxFolders.Shell;

// Mirrors src/NaxFolders.Shell/Protocol.h; both must change together.

[StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
internal struct SharedFence
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public int RolledUp;
    public int KeepVisible;
    public int ExpandOnHover;
    public uint BodyArgb;
    public uint HeaderArgb;
    public uint TextArgb;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = ShellProtocol.TitleLength)]
    public string Title;
    public int ScrollRow;
    public int ItemCount;
    public int Columns;
    public int VisibleRows;
    public int SlotLeft;
    public int SlotTop;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct SharedOwner
{
    public ulong Key;
    public int Fence;
    public int Order;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct SharedState
{
    public uint Magic;
    public uint Version;
    public uint Sequence;
    public uint ControllerProcessId;
    public long ControllerWindow;
    public int HiddenAll;
    public int PresentationOpacity;
    public int DiagnosticMode;
    public int HeaderHeight;
    public int FontHeight;
    public int AlignToGrid;
    public int GridOriginX;
    public int GridOriginY;
    public int CellWidth;
    public int CellHeight;
    public int Padding;
    public int AnchorInset;
    public int Count;
    public int OwnerCount;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = ShellProtocol.MaxFences)]
    public SharedFence[] Fences;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = ShellProtocol.MaxOwners)]
    public SharedOwner[] Owners;
}

internal enum ShellEventKind
{
    Attached = 1,
    Detached = 2,
    PositionsChanged = 3,
    FenceRectChanged = 4,
    HeaderDoubleClick = 5,
    HeaderMenu = 6,
    DesktopDoubleClick = 7,
    RectangleDrawn = 8,
    IconsDragged = 9,

    /// <summary>The positions of the dragged icons follow the event as POINT values; Fence is 1 when the list is cut short.</summary>
    DragStarted = 10,
    PaintStatus = 11,
    HoverExpansion = 12,
    DesktopActivity = 13,
    DragProfile = 14,
    PositionsSnapshot = 15,
    ScrollChanged = 16,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct ShellEvent
{
    public ShellEventKind Kind;
    public int Fence;
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public int ScreenX;
    public int ScreenY;
}

internal static class ShellProtocol
{
    public const uint StateMagic = 0x4E414653;
    // Version 10: anonymous shared-memory handle and per-attachment token passed over a current-user named pipe.
    public const uint StateVersion = 10;
    public const int MaxOwners = 4096;
    public const int MinHeaderHeight = 16;
    public const int MaxHeaderHeight = 160;
    public const int MinFontHeight = 10;
    public const int MaxFontHeight = 96;
    /// <summary>Byte offset of SharedState.Sequence.</summary>
    public const int SequenceOffset = 8;
    public const int MaxFences = 64;
    public const int TitleLength = 64;
    public const string PipePrefix = "Naxterra.NaxFolders.Shell.Attach.";
    public const string AttachMessage = "Naxterra.NaxFolders.Shell.Attach.v10";
    public const string StateChangedMessage = "Naxterra.NaxFolders.Shell.StateChanged";
    public const string DetachMessage = "Naxterra.NaxFolders.Shell.Detach";
    public const string QueryPaintMessage = "Naxterra.NaxFolders.Shell.QueryPaint";
    public const string DiagnosticDragMessage = "Naxterra.NaxFolders.Shell.DiagnosticDrag";
    public const string PaintBatchMessage = "Naxterra.NaxFolders.Shell.PaintBatch";
    public const string SnapshotMessage = "Naxterra.NaxFolders.Shell.Snapshot";
    public const string DragMessage = "Naxterra.NaxFolders.Shell.Drag";
    public const int DragBegan = 1;
    public const int DragEnded = 2;
    public const int MaxDraggedPoints = 1024;
    public const string HookProcName = "NaxFoldersHookProc";

    /// <summary>The size the C++ side expects; checked at start so a mismatch never reaches Explorer.</summary>
    public const int StateSize = 80 + MaxFences * (16 * 4 + TitleLength * 2) + MaxOwners * 16;
}
