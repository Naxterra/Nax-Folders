// Shared layout of the data that Nax-Folders and its Explorer module exchange. The C# side mirrors these structures in
// src/NaxFolders/Shell/ShellProtocol.cs; both must change together.
#pragma once
#include <windows.h>

namespace nax
{
    constexpr unsigned int StateMagic = 0x4E414653; // "NAFS"
    // Version 10: anonymous shared-memory handle and per-attachment token passed over a current-user named pipe.
    constexpr unsigned int StateVersion = 10;
    constexpr int MaxOwners = 4096;
    // Both sides clamp the title bar and title font to these limits, so they snap fences to the same lines at any scale.
    constexpr int MinHeaderHeight = 16;
    constexpr int MaxHeaderHeight = 160;
    constexpr int MinFontHeight = 10;
    constexpr int MaxFontHeight = 96;
    // Fence coordinates outside this range in list pixels are refused.
    constexpr int MaxCoordinate = 65536;
    constexpr int MaxFences = 64;
    constexpr int TitleLength = 64;
    constexpr const wchar_t* AttachMessage = L"Naxterra.NaxFolders.Shell.Attach.v10";
    constexpr const wchar_t* StateChangedMessage = L"Naxterra.NaxFolders.Shell.StateChanged";
    constexpr const wchar_t* DetachMessage = L"Naxterra.NaxFolders.Shell.Detach";
    constexpr const wchar_t* QueryPaintMessage = L"Naxterra.NaxFolders.Shell.QueryPaint";
    constexpr const wchar_t* DiagnosticDragMessage = L"Naxterra.NaxFolders.Shell.DiagnosticDrag";
    constexpr const wchar_t* PaintBatchMessage = L"Naxterra.NaxFolders.Shell.PaintBatch";
    constexpr const wchar_t* SnapshotMessage = L"Naxterra.NaxFolders.Shell.Snapshot";
    // Posted to Nax-Folders when the matching WM_COPYDATA event could not be delivered in time: wParam DragBegan or
    // DragEnded, lParam the module instance in the high 32 bits and the number of the drag in the low 32 bits.
    constexpr const wchar_t* DragMessage = L"Naxterra.NaxFolders.Shell.Drag";
    constexpr WPARAM DragBegan = 1;
    constexpr WPARAM DragEnded = 2;

#pragma pack(push, 4)
    // One fence in desktop list view client pixels.
    struct SharedFence
    {
        int Left;
        int Top;
        int Right;
        int Bottom;
        int RolledUp;
        int KeepVisible;
        int ExpandOnHover;
        unsigned int BodyArgb;
        unsigned int HeaderArgb;
        unsigned int TextArgb;
        wchar_t Title[TitleLength];
        int ScrollRow;
        int ItemCount;
        int Columns;
        int VisibleRows;
        int SlotLeft;
        int SlotTop;
    };

    struct SharedOwner { unsigned long long Key; int Fence; int Order; };
    struct SharedState
    {
        unsigned int Magic;
        unsigned int Version;
        unsigned int Sequence;
        unsigned int ControllerProcessId;
        long long ControllerWindow;
        int HiddenAll;
        int PresentationOpacity;
        int DiagnosticMode;
        int HeaderHeight;
        int FontHeight;
        // Explorer's icon grid, when "align icons to grid" is on (AlignToGrid 1): fences snap to it while dragged, so
        // their icons move by whole cells and land on their slots at once.
        int AlignToGrid;
        int GridOriginX;
        int GridOriginY;
        int CellWidth;
        int CellHeight;
        int Padding;
        int AnchorInset;
        int Count;
        int OwnerCount;
        SharedFence Fences[MaxFences];
        SharedOwner Owners[MaxOwners];
    };

    enum class EventKind : int
    {
        // Top holds the module instance, which tags the drag messages of this attachment.
        Attached = 1,
        Detached = 2,
        PositionsChanged = 3,
        FenceRectChanged = 4,
        HeaderDoubleClick = 5,
        HeaderMenu = 6,
        DesktopDoubleClick = 7,
        RectangleDrawn = 8,
        // The user finished dragging icons; only then may icons join or leave fences. The dragged icons are still selected,
        // and their new positions follow the event as POINT values. Left holds the number of the drag, Top the module
        // instance, Fence is 1 when the list was cut short.
        IconsDragged = 9,
        // The user starts dragging icons, with the same fields as IconsDragged.
        DragStarted = 10,
        // Diagnostic only: Left/Top/Right are begun/finished/buffered frame counts, Bottom the draw result,
        // ScreenX/ScreenY the buffer/identity failure codes. Fence bit 0 is layered, remaining bits the fence count.
        PaintStatus = 11,
        // Fence is the temporarily revealed fence, or -1 when none is revealed. Top holds the module instance.
        HoverExpansion = 12,
        DesktopActivity = 13,
        DragProfile = 14,
        PositionsSnapshot = 15,
        ScrollChanged = 16,
    };

    constexpr int MaxDraggedPoints = 1024;

    // Sent with WM_COPYDATA; dwData holds the kind as well. A DragStarted event is followed by POINT values.
    struct ShellEvent
    {
        int Kind;
        int Fence;
        int Left;
        int Top;
        int Right;
        int Bottom;
        int ScreenX;
        int ScreenY;
    };
#pragma pack(pop)
    static_assert(sizeof(SharedFence) == 192);
    static_assert(sizeof(SharedOwner) == 16);
    static_assert(sizeof(SharedState) == 80 + MaxFences * sizeof(SharedFence) + MaxOwners * sizeof(SharedOwner));
}
