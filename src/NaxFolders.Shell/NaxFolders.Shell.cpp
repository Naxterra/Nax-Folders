// Nax-Folders' Explorer module. Nax-Folders loads it into the Explorer thread that owns the desktop icon list. It draws
// the fences behind Explorer's own icons, hides the icons of rolled-up fences, takes mouse input on fence title bars and
// edges, and reports what happened to Nax-Folders. All decisions about which icon belongs where stay in Nax-Folders.
//
// Rendering buffers are bounded and reused; allocation failures stay inside the module. Controller notifications use
// short timeouts, and the module detaches itself (restoring every icon) as soon as Nax-Folders ends.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <shlobj.h>
#include <exdisp.h>
#include <shlguid.h>
#include <cmath>
#include <vector>
#include "Protocol.h"
#include "IconSurface.h"
#include "PreviewPacer.h"
#include "EdgeSnapping.h"
#include "Viewport.h"
#include "DesktopBackdrop.h"

#pragma comment(lib, "comctl32.lib")
#pragma comment(lib, "msimg32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "uuid.lib")
#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "dcomp.lib")

using namespace nax;

namespace
{
    constexpr UINT_PTR SubclassId = 0x4E4146;
    constexpr UINT_PTR PositionsTimer = 0x4E4147;
    constexpr UINT_PTR HoverTimer = 0x4E4148;
    constexpr UINT_PTR PreviewTimer = 0x4E4149;
    constexpr UINT_PTR PaintBatchTimer = 0x4E414A;
    constexpr UINT_PTR FrameTimer = 0x4E414B;
    constexpr UINT_PTR FlushFrameTimer = 0x4E414C;
    constexpr UINT_PTR PreviewRetireTimer = 0x4E414D;
    constexpr UINT_PTR NoticeTimer = 0x4E414E;
    constexpr UINT_PTR DetachTimer = 0x4E414F;
    constexpr UINT_PTR ControllerTimer = 0x4E4150;
    constexpr UINT_PTR StateRetryTimer = 0x4E4151;
    constexpr int EdgeSize = 6;
    constexpr int CornerSize = 14;
    constexpr int MinWidth = 120;
    constexpr int MinHeight = 60;

    enum class DragMode { None, Move, Resize };
    enum Edge { EdgeLeft = 1, EdgeTop = 2, EdgeRight = 4, EdgeBottom = 8 };

    HWND g_list;
    HWND g_defView;
    bool g_attached;
    bool g_attaching;
    DWORD g_controllerPid;
    HWND g_controllerWindow;
    WPARAM g_token;
    const SharedState* g_publication;
    struct ControllerWatch { HWND List; WPARAM Token; } g_watch;
    // Shell calls on the desktop's folder view can pump messages. A detach that arrives meanwhile waits until they return,
    // so no caller continues with a released view or a freed icon surface.
    int g_shellCallDepth;
    bool g_detachPending;
    bool g_detached;
    struct ShellCall { ShellCall() { g_shellCallDepth++; } ~ShellCall() { g_shellCallDepth--; } };
    UINT g_stateMessage;
    UINT g_detachMessage;
    UINT g_dragMessage;
    int g_dragSequence;
    // Tags the drag messages of one attachment, so Nax-Folders can tell them from late messages of an earlier one.
    unsigned int g_instanceId;
    SharedState g_state;
    IconSurface g_icons;
    DesktopBackdrop g_backdrop;
    bool g_capturing;
    bool g_passthrough;
    bool g_surfaceDirty;
    bool g_capturingDragIcons;
    bool g_ensuringItemKeys;
    int g_observedFrames, g_iconUploads;
    int g_backgroundAtDragStart;
    std::unordered_map<int, unsigned long long> g_itemKeys;
    bool g_buffering;
    bool g_replaying;
    unsigned int g_drawDepth;
    bool g_renderBusy;
    int g_beginFrames, g_endFrames, g_bufferedFrames, g_lastDrawResult;
    int g_identityFailure;
    IFolderView* g_folderView;
    bool g_clearOnly;
    bool g_layered;
    HANDLE g_controllerProcess;
    HANDLE g_controllerWait;
    HFONT g_font;
    int g_fontHeight;

    DragMode g_drag = DragMode::None;
    int g_dragFence = -1;
    int g_dragEdges;
    POINT g_dragStart;
    RECT g_dragOriginal;
    RECT g_dragRect;
    HWND g_ghost;
    SIZE g_ghostSize;
    HINSTANCE g_instance;
    POINT g_bandStart;
    bool g_bandPossible;
    int g_hoverFence = -1;
    bool g_iconDragging;
    bool g_previewActive;
    bool g_previewRetiring;
    int g_previewRetired, g_previewRetireTimeouts;
    int g_previewRetireBlocked, g_previewRetireAttempts;
    bool g_itemLayoutReusable;
    bool g_stateDeferred;
    PreviewPacer g_previewPacer;
    bool g_previewTimerPending;
    bool g_lastPreviewValid;
    RECT g_lastPreviewRect;
    std::unique_ptr<ArgbSurface> g_dragIcons;
    bool g_needsWakePaint;
    struct Metric { int Count = 0; int MaxUs = 0; int TotalUs = 0; };
    struct DragProfile { Metric Begin, Update, Preview, Paint, Commit, Replay; int DirectReplays = 0; int Identities = 0; int MaxPreviewGapUs = 0; LONGLONG LastPreview = 0; int EnumerateUs = 0; int PositionUs = 0; int MovedItems = 0; int NotifyUs = 0; int Batches = 0; int SuppressedPaints = 0; int NestedPaints = 0; int MaxDrawDepth = 0; } g_profile;
    int g_previewError;
    bool g_committing;
    LONGLONG g_paintStarted;
    int g_paintBatchDepth;
    bool g_paintDeferred;
    bool g_batchMoves;
    UINT g_currentListMessage;
    LONGLONG g_lastFrame;
    bool g_framePending;
    bool g_forceFrame;
    unsigned long long g_paintSerial;
    unsigned long long g_currentPaintSerial;
    unsigned long long g_composedPaintSerial;
    bool g_framePosted;
    int g_scrollFence = -1, g_scrollGrab, g_wheelFence = -1, g_wheelRemainder;
    unsigned long long IdentityKey(const wchar_t* value);
    bool ScrollFence(int fence, int row);
    void RevealItem(unsigned long long key);
    UINT RevealItemMessage() { static UINT message = RegisterWindowMessageW(L"Naxterra.NaxFolders.Shell.RevealItem"); return message; }
    UINT RevealItemIndexMessage() { static UINT message = RegisterWindowMessageW(L"Naxterra.NaxFolders.Shell.RevealItemIndex"); return message; }
    bool RestoreParkedIcons();
    int OwnerOfKey(unsigned long long key);
    int ItemOwner(int index)
    {
        auto found = g_itemKeys.find(index);
        if (found != g_itemKeys.end()) return OwnerOfKey(found->second);
        if (!(GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA))
            return OwnerOfKey(static_cast<unsigned int>(SendMessageW(g_list, LVM_MAPINDEXTOID, index, 0)));
        return -1;
    }
    UINT FlushFrameMessage() { static UINT message = RegisterWindowMessageW(L"Naxterra.NaxFolders.Shell.FlushFrame"); return message; }
    void QueueFrame()
    {
        // After a detach the subclass is gone; a timer armed now would leave g_framePosted set for the next attachment.
        if (g_framePosted || g_detached) return;
        g_framePosted = true;
        if (!PostMessageW(g_list, FlushFrameMessage(), g_token, 0)) g_framePosted = false;
        else SetTimer(g_list, FlushFrameTimer, 300, nullptr);
    }
    bool DetachMustWait() { return g_shellCallDepth > 0 || g_renderBusy || g_committing; }
    bool StartPaintBatch(bool positions = false);
    void FinishPaintBatch();
    void EndPaintBatch();
    bool UpdateDesktopBackdrop();
    bool PassThroughIconPaints();
    void EnsureItemKeys(bool suppressQueue = false);
    void ResetDirtySurfaceForNativePassThrough(bool force = false);
    void CompletePreviewTransition(bool completedFrame = false);
    LONGLONG Ticks() { LARGE_INTEGER value; QueryPerformanceCounter(&value); return value.QuadPart; }
    LONGLONG Frequency() { static LONGLONG value = [] { LARGE_INTEGER frequency; QueryPerformanceFrequency(&frequency); return frequency.QuadPart; }(); return value; }
    int Microseconds(LONGLONG duration)
    {
        return static_cast<int>(min(2000000000LL, duration * 1000000 / Frequency()));
    }
    void Record(Metric& metric, LONGLONG start)
    {
        int elapsed = Microseconds(Ticks() - start);
        metric.Count++; metric.MaxUs = max(metric.MaxUs, elapsed); metric.TotalUs += elapsed;
    }
    struct Measure { Metric& Value; LONGLONG Start = Ticks(); ~Measure() { Record(Value, Start); } };

    RECT FullRect(const SharedFence& fence) { return { fence.Left, fence.Top, fence.Right, fence.Bottom }; }

    RECT HeaderRect(const SharedFence& fence)
    {
        return { fence.Left, fence.Top, fence.Right, min(fence.Bottom, fence.Top + g_state.HeaderHeight) };
    }

    RECT BodyRect(const SharedFence& fence)
    {
        return { fence.Left, min(fence.Bottom, fence.Top + g_state.HeaderHeight), fence.Right, fence.Bottom };
    }

    bool IsShown(const SharedFence& fence) { return !g_state.HiddenAll || fence.KeepVisible; }
    bool IsRolled(const SharedFence& fence)
    {
        return fence.RolledUp && (g_hoverFence < 0 || g_hoverFence >= g_state.Count || &fence != &g_state.Fences[g_hoverFence]);
    }

    HWND Controller()
    {
        DWORD owner = 0;
        return g_controllerWindow && GetWindowThreadProcessId(g_controllerWindow, &owner) && owner == g_controllerPid
            ? g_controllerWindow : nullptr;
    }

    // Returns false when Nax-Folders did not take the event in time.
    bool SendEvent(EventKind kind, int fence, const RECT& rect, POINT screen, const std::vector<POINT>& points = {}, UINT timeout = 250)
    {
        HWND target = Controller();
        if (!target) return false;
        // The user just clicked the desktop, so Explorer holds the foreground. Nax-Folders may take it over for the menu or
        // dialog it shows next; without that, its menu would not close when clicking elsewhere.
        if (kind == EventKind::HeaderMenu || kind == EventKind::HeaderDoubleClick || kind == EventKind::RectangleDrawn || kind == EventKind::DesktopDoubleClick)
        {
            AllowSetForegroundWindow(g_controllerPid);
        }
        ShellEvent event = { static_cast<int>(kind), fence, rect.left, rect.top, rect.right, rect.bottom, screen.x, screen.y };
        std::vector<BYTE> buffer(sizeof(event) + points.size() * sizeof(POINT));
        memcpy(buffer.data(), &event, sizeof(event));
        if (!points.empty()) memcpy(buffer.data() + sizeof(event), points.data(), points.size() * sizeof(POINT));
        COPYDATASTRUCT data = { g_token, static_cast<DWORD>(buffer.size()), buffer.data() };
        DWORD_PTR result = 0;
        // Nax-Folders copies the event and returns at once; a hung Nax-Folders must not hold up the desktop.
        return SendMessageTimeoutW(target, WM_COPYDATA, reinterpret_cast<WPARAM>(g_list), reinterpret_cast<LPARAM>(&data), SMTO_ABORTIFHUNG, timeout, &result) && result;
    }

    void SendEvent(EventKind kind) { SendEvent(kind, -1, RECT{}, POINT{}); }

    void PostDrag(WPARAM what, int sequence)
    {
        LPARAM tagged = static_cast<LPARAM>((static_cast<unsigned long long>(g_instanceId) << 32) | static_cast<unsigned int>(sequence));
        if (HWND target = Controller()) PostMessageW(target, g_dragMessage, (g_token & ~WPARAM{0xFFFF}) | what, tagged);
    }

    // Fence moves and scroll positions that Nax-Folders did not take in time. They are sent again, and newer fence states
    // from Nax-Folders wait until it has them, so a slow moment in Nax-Folders does not put a moved fence back. ScreenX
    // carries the sequence of the publication the fence index refers to. ScreenY numbers the report: a send that timed
    // out may still reach Nax-Folders later, so a retry can arrive twice, and Nax-Folders takes each number once.
    struct Notice { EventKind Kind; int Fence; RECT Rect; unsigned int Sequence; ULONGLONG Since; int Serial; };
    std::vector<Notice> g_notices;
    int g_noticeTries;
    int g_noticeSerial;
    constexpr ULONGLONG NoticeLifetime = 5000;
    constexpr size_t MaxNotices = 2 * MaxFences;

    void Notify(EventKind kind, int fence, const RECT& rect)
    {
        unsigned int sequence = g_state.Sequence;
        int serial = g_noticeSerial = g_noticeSerial == INT_MAX ? 1 : g_noticeSerial + 1;
        if (g_notices.empty() && SendEvent(kind, fence, rect, POINT{ static_cast<LONG>(sequence), serial })) return;
        // A newer report about the same fence replaces the older one. One report per kind and fence fits, so the queue
        // only fills up with reports about fences that no longer exist; then a scroll report gives way first, since
        // losing it costs only the scroll position, and a fence move only when no scroll report is left.
        std::erase_if(g_notices, [&](const Notice& notice) { return notice.Kind == kind && notice.Fence == fence; });
        if (g_notices.size() >= MaxNotices)
        {
            auto scroll = std::find_if(g_notices.begin(), g_notices.end(), [](const Notice& notice) { return notice.Kind == EventKind::ScrollChanged; });
            g_notices.erase(scroll != g_notices.end() ? scroll : g_notices.begin());
        }
        g_notices.push_back({ kind, fence, rect, sequence, GetTickCount64(), serial });
        if (g_notices.size() == 1) { g_noticeTries = 0; SetTimer(g_list, NoticeTimer, 100, nullptr); }
    }

    void RetryNotices()
    {
        while (!g_notices.empty())
        {
            Notice& next = g_notices.front();
            // A retry waits at most 20 ms, so a busy controller costs Explorer's desktop thread little. A report is given up
            // after about five seconds; the controller then gets the next publication.
            if (!SendEvent(next.Kind, next.Fence, next.Rect, POINT{ static_cast<LONG>(next.Sequence), next.Serial }, {}, 20)
                && GetTickCount64() - next.Since < NoticeLifetime)
            {
                // 100, 200, 400 and then 800 ms between tries.
                g_noticeTries++;
                SetTimer(g_list, NoticeTimer, 100u << (std::min)(g_noticeTries, 3), nullptr);
                return;
            }
            g_notices.erase(g_notices.begin());
        }
        KillTimer(g_list, NoticeTimer);
        if (g_stateDeferred) { g_stateDeferred = false; PostMessageW(g_list, g_stateMessage, g_token, 0); }
    }

    // The positions of the selected icons, which are the dragged ones during and right after a drag. Returns false when
    // there were more than fit in one message.
    bool SelectedPositions(std::vector<POINT>& positions)
    {
        positions.clear();
        for (int index = -1; (index = static_cast<int>(SendMessageW(g_list, LVM_GETNEXTITEM, index, LVNI_SELECTED))) >= 0;)
        {
            POINT position = {};
            if (!SendMessageW(g_list, LVM_GETITEMPOSITION, index, reinterpret_cast<LPARAM>(&position))) continue;
            // Icons of rows a fence scrolled out of view are parked off-screen. A Ctrl+A selection includes them, but the
            // user cannot have meant to drag them, so they never count as dragged.
            if (IsParkedPosition(position)) continue;
            if (positions.size() >= MaxDraggedPoints) return false;
            positions.push_back(position);
        }
        return true;
    }

    // Shared memory can be written by any program of the session; values that could stall the desktop are refused.
    void NormalizeState(SharedState& state)
    {
        state.Count = (std::clamp)(state.Count, 0, MaxFences);
        state.OwnerCount = (std::clamp)(state.OwnerCount, 0, MaxOwners);
        state.HeaderHeight = (std::clamp)(state.HeaderHeight, MinHeaderHeight, MaxHeaderHeight);
        state.FontHeight = (std::clamp)(state.FontHeight, MinFontHeight, MaxFontHeight);
        if (state.CellWidth < 16 || state.CellHeight < 16 || state.CellWidth > 512 || state.CellHeight > 512)
        {
            // Unknown cells disable grid alignment and scrolling; every user of the cells checks for at least 16 pixels.
            state.AlignToGrid = 0;
            state.CellWidth = 0; state.CellHeight = 0;
            state.GridOriginX = 0; state.GridOriginY = 0;
        }
        else
        {
            state.GridOriginX = ((state.GridOriginX % state.CellWidth) + state.CellWidth) % state.CellWidth;
            state.GridOriginY = ((state.GridOriginY % state.CellHeight) + state.CellHeight) % state.CellHeight;
        }
        state.Padding = (std::clamp)(state.Padding, 0, 32);
        state.PresentationOpacity = (std::clamp)(state.PresentationOpacity, 0, 255);
        state.AnchorInset = (std::clamp)(state.AnchorInset, 0, 256);
        auto coordinate = [](int& value) { value = (std::clamp)(value, -MaxCoordinate, MaxCoordinate); };
        for (int i = 0; i < state.Count; i++)
        {
            auto& fence = state.Fences[i];
            fence.Title[TitleLength - 1] = 0;
            coordinate(fence.Left); coordinate(fence.Top); coordinate(fence.Right); coordinate(fence.Bottom);
            coordinate(fence.SlotLeft); coordinate(fence.SlotTop);
            fence.Right = (std::max)(fence.Right, fence.Left);
            fence.Bottom = (std::max)(fence.Bottom, fence.Top);
            fence.Columns = (std::clamp)(fence.Columns, 1, 4096);
            fence.VisibleRows = (std::clamp)(fence.VisibleRows, 1, 4096);
            fence.ItemCount = (std::clamp)(fence.ItemCount, 0, 4096);
            fence.ScrollRow = (std::clamp)(fence.ScrollRow, 0, MaximumScrollRow(fence));
        }
        for (int i = 0; i < state.OwnerCount; i++)
            if (state.Owners[i].Fence < 0 || state.Owners[i].Fence >= state.Count) state.Owners[i].Fence = -1;
    }

    // Nax-Folders sets Sequence to zero while it writes and to the new number afterwards. A copy is taken only when the
    // number is the same, and not zero, before and after copying, so a publication is never read half-written.
    bool CopyPublishedState(const SharedState* view, SharedState& copy)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            unsigned int before = *reinterpret_cast<const volatile unsigned int*>(&view->Sequence);
            MemoryBarrier();
            if (before != 0)
            {
                memcpy(&copy, view, sizeof(SharedState));
                MemoryBarrier();
                if (*reinterpret_cast<const volatile unsigned int*>(&view->Sequence) == before) return true;
            }
            YieldProcessor();
        }
        return false;
    }

    bool ReadState()
    {
        if (!g_publication) return false;
        auto copy = std::make_unique<SharedState>();
        if (!CopyPublishedState(g_publication, *copy) || copy->Magic != StateMagic || copy->Version != StateVersion ||
            copy->ControllerProcessId != g_controllerPid || copy->ControllerWindow != reinterpret_cast<LONG_PTR>(g_controllerWindow))
            return false;
        NormalizeState(*copy);
        g_state = *copy;
        return true;
    }

    unsigned long long PresentationStamp(const SharedState& state)
    {
        unsigned long long stamp = 14695981039346656037ULL;
        auto add = [&](const void* value, size_t count)
        {
            const auto* bytes = static_cast<const BYTE*>(value);
            for (size_t i = 0; i < count; i++) stamp = (stamp ^ bytes[i]) * 1099511628211ULL;
        };
        // Controller identity and publication sequence do not change any pixels.
        add(&state.HiddenAll, offsetof(SharedState, Fences) - offsetof(SharedState, HiddenAll));
        add(state.Fences, static_cast<size_t>(state.Count) * sizeof(SharedFence));
        add(state.Owners, static_cast<size_t>(state.OwnerCount) * sizeof(SharedOwner));
        return stamp;
    }

    // Fills a rectangle with one premultiplied ARGB color, so it shows correctly in Explorer's layered icon view.
    void FillArgb(HDC dc, const RECT& rect, unsigned int argb)
    {
        BYTE alpha = static_cast<BYTE>(argb >> 24);
        if (alpha == 0 || rect.right <= rect.left || rect.bottom <= rect.top) return;
        BITMAPINFO info = {};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = 1;
        info.bmiHeader.biHeight = -1;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        void* bits = nullptr;
        HBITMAP bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        if (!bitmap) return;
        auto channel = [&](int shift) { return static_cast<DWORD>(((argb >> shift) & 0xFF) * alpha / 255); };
        *static_cast<DWORD*>(bits) = (DWORD(alpha) << 24) | (channel(16) << 16) | (channel(8) << 8) | channel(0);
        HDC memory = CreateCompatibleDC(dc);
        HGDIOBJ old = SelectObject(memory, bitmap);
        BLENDFUNCTION blend = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        AlphaBlend(dc, rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top, memory, 0, 0, 1, 1, blend);
        SelectObject(memory, old);
        DeleteDC(memory);
        DeleteObject(bitmap);
    }

    HFONT TitleFont()
    {
        if (g_font && g_fontHeight == g_state.FontHeight) return g_font;
        if (g_font) DeleteObject(g_font);
        g_fontHeight = g_state.FontHeight;
        g_font = CreateFontW(-g_fontHeight, 0, 0, 0, FW_SEMIBOLD, 0, 0, 0, DEFAULT_CHARSET, 0, 0, ANTIALIASED_QUALITY, 0, L"Segoe UI");
        return g_font;
    }

    // GDI text has no alpha, so it is drawn white on black into a buffer whose coverage becomes the alpha channel.
    void DrawTitle(HDC dc, const RECT& rect, const wchar_t* text, unsigned int argb, int margin = 6, UINT flags = DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX)
    {
        int width = rect.right - rect.left, height = rect.bottom - rect.top;
        if (width <= 2 * margin || height <= 0 || !text[0]) return;
        BITMAPINFO info = {};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        void* bits = nullptr;
        HBITMAP bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        if (!bitmap) return;
        HDC memory = CreateCompatibleDC(dc);
        HGDIOBJ old = SelectObject(memory, bitmap);
        HGDIOBJ oldFont = SelectObject(memory, TitleFont());
        SetBkMode(memory, TRANSPARENT);
        SetTextColor(memory, RGB(255, 255, 255));
        RECT local = { margin, 0, width - margin, height };
        DrawTextW(memory, text, -1, &local, flags);
        BYTE red = (argb >> 16) & 0xFF, green = (argb >> 8) & 0xFF, blue = argb & 0xFF, opacity = argb >> 24;
        auto pixel = static_cast<DWORD*>(bits);
        for (int i = 0; i < width * height; i++)
        {
            DWORD coverage = (pixel[i] & 0xFF) * opacity / 255;
            pixel[i] = coverage ? (coverage << 24) | ((red * coverage / 255) << 16) | ((green * coverage / 255) << 8) | (blue * coverage / 255) : 0;
        }
        BLENDFUNCTION blend = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        AlphaBlend(dc, rect.left, rect.top, width, height, memory, 0, 0, width, height, blend);
        SelectObject(memory, oldFont);
        SelectObject(memory, old);
        DeleteDC(memory);
        DeleteObject(bitmap);
    }

    // Writes into a private ARGB buffer (for example the drag preview), never Explorer's retained icon surface.
    void CopyArgb(HDC dc, const RECT& target, unsigned int argb)
    {
        RECT clip;
        if (GetClipBox(dc, &clip) == NULLREGION) return;
        RECT rect;
        if (!IntersectRect(&rect, &target, &clip)) return;
        int width = rect.right - rect.left, height = rect.bottom - rect.top;
        BITMAPINFO info = {};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        void* bits = nullptr;
        HBITMAP bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        if (!bitmap) return;
        BYTE alpha = static_cast<BYTE>(argb >> 24);
        auto channel = [&](int shift) { return static_cast<DWORD>(((argb >> shift) & 0xFF) * alpha / 255); };
        DWORD value = (DWORD(alpha) << 24) | (channel(16) << 16) | (channel(8) << 8) | channel(0);
        auto pixel = static_cast<DWORD*>(bits);
        for (int i = 0; i < width * height; i++) pixel[i] = value;
        HDC memory = CreateCompatibleDC(dc);
        HGDIOBJ old = SelectObject(memory, bitmap);
        BitBlt(dc, rect.left, rect.top, width, height, memory, 0, 0, SRCCOPY);
        SelectObject(memory, old);
        DeleteDC(memory);
        DeleteObject(bitmap);
    }

    // Clips to a rounded rectangle and draws a 1 px translucent border with premultiplied ARGB alpha.
    void DrawRoundedBorder(HDC dc, const RECT& rect, int diameter, unsigned int argb)
    {
        if ((argb >> 24) == 0 || rect.right - rect.left < 4 || rect.bottom - rect.top < 4) return;
        HRGN outer = CreateRoundRectRgn(rect.left, rect.top, rect.right + 1, rect.bottom + 1, diameter, diameter);
        HRGN inner = CreateRoundRectRgn(rect.left + 1, rect.top + 1, rect.right, rect.bottom, max(2, diameter - 2), max(2, diameter - 2));
        if (outer && inner)
        {
            CombineRgn(outer, outer, inner, RGN_DIFF);
            int saved = SaveDC(dc);
            ExtSelectClipRgn(dc, outer, RGN_AND);
            FillArgb(dc, rect, argb);
            RestoreDC(dc, saved);
        }
        if (outer) DeleteObject(outer);
        if (inner) DeleteObject(inner);
    }

    void DrawHeaderChevron(HDC dc, const RECT& header, bool rolledUp, unsigned int textArgb)
    {
        int height = header.bottom - header.top;
        int width = header.right - header.left;
        if (width < 48 || height < 14) return;
        unsigned int chevronArgb = (textArgb & 0xFFFFFF) | ((((textArgb >> 24) * 140) / 255) << 24);
        int chevronWidth = max(14, min(height, 24));
        RECT box = { header.right - chevronWidth - 4, header.top, header.right - 4, header.bottom };
        DrawTitle(dc, box, rolledUp ? L"\u25B8" : L"\u25BE", chevronArgb, 0, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    }

    RECT TitleRectForHeader(const RECT& header)
    {
        int width = header.right - header.left;
        int height = header.bottom - header.top;
        if (width < 48 || height < 14) return header;
        int reserve = max(14, min(height, 24)) + 4;
        return { header.left + reserve, header.top, header.right - reserve, header.bottom };
    }

    void PaintFences(HDC dc)
    {
        if (g_state.PresentationOpacity == 0) return;
        auto faded = [](DWORD color) { return (color & 0xFFFFFF) | (((color >> 24) * g_state.PresentationOpacity / 255) << 24); };
        for (int i = 0; i < g_state.Count; i++)
        {
            const SharedFence& fence = g_state.Fences[i];
            if (!IsShown(fence)) continue;
            if (g_previewActive && i == g_dragFence) continue;
            RECT header = HeaderRect(fence);
            bool rolled = IsRolled(fence);
            RECT shown = rolled ? header : FullRect(fence);
            int diameter = min(12, min(shown.right - shown.left, shown.bottom - shown.top) / 2);
            int saved = SaveDC(dc);
            HRGN clip = diameter >= 4 ? CreateRoundRectRgn(shown.left, shown.top, shown.right + 1, shown.bottom + 1, diameter, diameter) : nullptr;
            if (clip) ExtSelectClipRgn(dc, clip, RGN_AND);
            FillArgb(dc, shown, faded(fence.BodyArgb));
            FillArgb(dc, header, faded(fence.HeaderArgb));
            DrawTitle(dc, TitleRectForHeader(header), fence.Title, faded(fence.TextArgb));
            DrawHeaderChevron(dc, header, rolled, faded(fence.TextArgb));
            if (!rolled && MaximumScrollRow(fence) > 0)
            {
                FillArgb(dc, ScrollTrack(fence, g_state.HeaderHeight), faded(0x30000000));
                FillArgb(dc, ScrollThumb(fence, g_state.HeaderHeight), faded(0x90A0A8B0));
            }
            RestoreDC(dc, saved);
            if (clip) DeleteObject(clip);
            DrawRoundedBorder(dc, shown, max(2, diameter), faded(0x28FFFFFF));
        }
    }

    std::vector<RECT> FrameAreas()
    {
        std::vector<RECT> areas;
        if (g_clearOnly || !g_state.PresentationOpacity) return areas;
        for (int i = 0; i < g_state.Count; i++)
        {
            const SharedFence& fence = g_state.Fences[i];
            if (IsShown(fence) && !(g_previewActive && i == g_dragFence)) areas.push_back(IsRolled(fence) ? HeaderRect(fence) : FullRect(fence));
        }
        return areas;
    }

    bool UpdateDesktopBackdrop()
    {
        if (!g_attached || !g_layered) return false;
        bool behindView = DesktopBackdrop::CanSitBehindView(g_defView);
        unsigned long long stamp = 14695981039346656037ULL;
        auto add = [&](const void* value, size_t bytes)
        {
            const auto* data = static_cast<const BYTE*>(value);
            for (size_t i = 0; i < bytes; i++) stamp = (stamp ^ data[i]) * 1099511628211ULL;
        };
        add(&g_state.HiddenAll, sizeof(g_state.HiddenAll)); add(&g_state.PresentationOpacity, sizeof(g_state.PresentationOpacity));
        add(&g_state.HeaderHeight, sizeof(g_state.HeaderHeight)); add(&g_state.FontHeight, sizeof(g_state.FontHeight));
        add(&g_state.Count, sizeof(g_state.Count)); add(g_state.Fences, static_cast<size_t>(g_state.Count) * sizeof(SharedFence));
        int previewFence = g_previewActive ? g_dragFence : -1;
        add(&g_hoverFence, sizeof(g_hoverFence)); add(&previewFence, sizeof(previewFence));
        if (!behindView) add(&g_icons.Revision, sizeof(g_icons.Revision));
        try
        {
            return g_backdrop.Update(g_list, g_defView, g_instance, stamp, [behindView](ArgbSurface& image)
            {
                PaintFences(image.Dc);
                if (!behindView) g_icons.PreserveIcons(image, static_cast<BYTE>(g_state.PresentationOpacity));
            });
        }
        catch (...) { return false; }
    }

    // Requests an icon repaint without ever clearing or painting over the icon plane ourselves.
    void ForgetArea(const RECT& area)
    {
        if (IsRectEmpty(&area)) return;
        bool erase = PassThroughIconPaints();
        InvalidateRect(g_list, &area, erase ? TRUE : FALSE);
        // The retained surface already owns unchanged glyphs. Querying owner-data item bounds or forcing item redraws
        // here makes Explorer synchronously repaint during each query, defeating the retained surface.
        if (g_layered) return;
        int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
        int first = count, last = -1;
        for (int index = 0; index < count; index++)
        {
            RECT item = {};
            item.left = LVIR_BOUNDS;
            if (!SendMessageW(g_list, LVM_GETITEMRECT, index, reinterpret_cast<LPARAM>(&item))) continue;
            RECT overlap;
            if (IntersectRect(&overlap, &item, &area)) { first = min(first, index); last = index; }
        }
        // Explorer may paint synchronously for LVM_REDRAWITEMS. One request per icon caused quadratic repaint work.
        if (last >= first) SendMessageW(g_list, LVM_REDRAWITEMS, first, last);
    }

    // Repaints every fence area and every icon in it, for example after the fences changed.
    void ForgetAllFences()
    {
        for (int i = 0; i < g_state.Count; i++) ForgetArea(FullRect(g_state.Fences[i]));
    }

    void RedrawAllItems()
    {
        if (g_layered)
        {
            bool erase = PassThroughIconPaints();
            InvalidateRect(g_list, nullptr, erase ? TRUE : FALSE);
            return;
        }
        LRESULT count = SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0);
        if (count > 0) SendMessageW(g_list, LVM_REDRAWITEMS, 0, count - 1);
    }

    void PaintTransitionFrame()
    {
        if (g_paintBatchDepth) return;
        ShellCall call;
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
        g_forceFrame = true;
        // InvalidateRect alone can validate an owner-data list without drawing any item. Mark the entire range
        // dirty once so a source-hide/drop always gets a completed custom-draw frame, even under the preview.
        int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
        if (count > 0) SendMessageW(g_list, LVM_REDRAWITEMS, 0, count - 1);
        bool erase = PassThroughIconPaints();
        InvalidateRect(g_list, nullptr, erase ? TRUE : FALSE);
        // The layered Explorer view owns the composed target. Updating its list alone can produce no custom-draw
        // completion and leave the preview waiting until its timeout. Repaint the owner and its children together.
        RedrawWindow(g_defView, nullptr, nullptr, RDW_INVALIDATE | (erase ? RDW_ERASE : 0) | RDW_ALLCHILDREN | RDW_UPDATENOW);
    }

    void SetHoverFence(int next)
    {
        if (next == g_hoverFence) return;
        int previous = g_hoverFence;
        g_hoverFence = next;
        if (PassThroughIconPaints()) EnsureItemKeys();
        else g_needsWakePaint = true;
        UpdateDesktopBackdrop();
        if (previous >= 0 && previous < g_state.Count) ForgetArea(FullRect(g_state.Fences[previous]));
        if (next >= 0) ForgetArea(FullRect(g_state.Fences[next]));
        if (next >= 0) SetTimer(g_list, HoverTimer, 100, nullptr);
        else KillTimer(g_list, HoverTimer);
        SendEvent(EventKind::HoverExpansion, next, RECT{0, static_cast<LONG>(g_instanceId), 0, 0}, POINT{});
    }

    void UpdateHover(POINT point)
    {
        // Keep the source visible for the entire Explorer drag, including its nested message loop.
        if (g_drag != DragMode::None || g_iconDragging) return;
        int next = -1;
        for (int i = g_state.Count - 1; i >= 0; i--)
        {
            const SharedFence& fence = g_state.Fences[i];
            if (!IsShown(fence)) continue;
            RECT shown = IsRolled(fence) ? HeaderRect(fence) : FullRect(fence);
            if (!PtInRect(&shown, point)) continue;
            if (fence.RolledUp && fence.ExpandOnHover) next = i;
            break;
        }
        SetHoverFence(next);
    }

    // An icon is hidden when all icons are hidden or when it lies in the body of a rolled-up fence.
    bool IsItemHidden(int index)
    {
        if (g_state.PresentationOpacity == 0) return true;
        if (int owner = ItemOwner(index); owner >= 0 && owner < g_state.Count)
        {
            const auto& fence = g_state.Fences[owner];
            return (g_state.HiddenAll && !fence.KeepVisible) || IsRolled(fence) || (g_previewActive && owner == g_dragFence);
        }
        if (!g_state.HiddenAll)
        {
            bool anyRolled = false;
            for (int i = 0; i < g_state.Count; i++) anyRolled |= IsRolled(g_state.Fences[i]);
            if (!anyRolled && !g_previewActive) return false;
        }
        RECT item = {};
        item.left = LVIR_ICON;
        if (!SendMessageW(g_list, LVM_GETITEMRECT, index, reinterpret_cast<LPARAM>(&item))) return false;
        POINT center = { (item.left + item.right) / 2, (item.top + item.bottom) / 2 };
        if (g_previewActive)
        {
            RECT source = BodyRect(g_state.Fences[g_dragFence]);
            if (PtInRect(&source, center)) return true;
        }
        for (int i = g_state.Count - 1; i >= 0; i--)
        {
            const SharedFence& fence = g_state.Fences[i];
            RECT body = BodyRect(fence);
            if (!PtInRect(&body, center)) continue;
            if (g_state.HiddenAll) return !fence.KeepVisible || IsRolled(fence);
            return IsRolled(fence);
        }
        return g_state.HiddenAll != 0;
    }

    bool AnyHiding()
    {
        if (g_state.HiddenAll || g_previewActive || g_state.PresentationOpacity == 0) return true;
        for (int i = 0; i < g_state.Count; i++)
        {
            if (IsRolled(g_state.Fences[i])) return true;
        }
        return false;
    }

    bool PassThroughIconPaints()
    {
        return g_backdrop.Ready() && g_backdrop.BehindView() && !g_clearOnly &&
            g_state.PresentationOpacity == 255 && !g_surfaceDirty;
    }

    bool ObserveIconPaints()
    {
        // A refresh/reposition can leave pixels at obsolete desktop cells. Observing item paints alone cannot erase
        // those pixels; finish the requested composition with the updated layout before using the read-only path.
        return g_backdrop.Ready() && !g_backdrop.BehindView() && g_itemLayoutReusable && !g_forceFrame && !g_clearOnly && !g_needsWakePaint &&
            g_state.PresentationOpacity == 255 && !AnyHiding();
    }

    void ResetDirtySurfaceForNativePassThrough(bool force)
    {
        if ((!g_surfaceDirty && !force) || !g_backdrop.Ready() || !g_backdrop.BehindView() || g_state.PresentationOpacity != 255) return;
        KillTimer(g_list, FlushFrameTimer);
        g_framePosted = false;
        KillTimer(g_list, FrameTimer);
        g_framePending = false;
        g_surfaceDirty = false;
        g_icons.Reset();
        g_itemLayoutReusable = false;
        g_needsWakePaint = false;
        g_forceFrame = false;
        int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
        if (count > 0) SendMessageW(g_list, LVM_REDRAWITEMS, 0, count - 1);
        RedrawWindow(g_defView, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
    }

    int HeaderAt(POINT point)
    {
        for (int i = g_state.Count - 1; i >= 0; i--)
        {
            const SharedFence& fence = g_state.Fences[i];
            RECT header = HeaderRect(fence);
            if (IsShown(fence) && PtInRect(&header, point)) return i;
        }
        return -1;
    }

    int ScrollbarAt(POINT point)
    {
        for (int i = g_state.Count - 1; i >= 0; i--)
            if (IsShown(g_state.Fences[i]) && !IsRolled(g_state.Fences[i]) && MaximumScrollRow(g_state.Fences[i]) > 0)
            {
                RECT track = ScrollTrack(g_state.Fences[i], g_state.HeaderHeight);
                if (PtInRect(&track, point)) return i;
            }
        return -1;
    }

    int FenceAt(POINT point, bool* inRolledBody)
    {
        *inRolledBody = false;
        for (int i = g_state.Count - 1; i >= 0; i--)
        {
            const SharedFence& fence = g_state.Fences[i];
            if (!IsShown(fence)) continue;
            RECT full = FullRect(fence);
            if (!PtInRect(&full, point)) continue;
            RECT header = HeaderRect(fence);
            if (IsRolled(fence) && !PtInRect(&header, point))
            {
                *inRolledBody = true;
                continue;
            }
            return i;
        }
        return -1;
    }

    int EdgesAt(POINT point, int* fenceIndex)
    {
        for (int i = g_state.Count - 1; i >= 0; i--)
        {
            const SharedFence& fence = g_state.Fences[i];
            if (!IsShown(fence) || IsRolled(fence)) continue;
            RECT outer = { fence.Left - 2, fence.Top - 2, fence.Right + 2, fence.Bottom + 2 };
            if (!PtInRect(&outer, point)) continue;
            int edges = 0;
            if (point.x < fence.Left + EdgeSize) edges |= EdgeLeft;
            if (point.x >= fence.Right - EdgeSize) edges |= EdgeRight;
            if (point.y >= fence.Bottom - EdgeSize) edges |= EdgeBottom;
            if (point.y < fence.Top + 3) edges |= EdgeTop;
            if (point.x >= fence.Right - CornerSize && point.y >= fence.Bottom - CornerSize) edges = EdgeRight | EdgeBottom;
            if (edges)
            {
                *fenceIndex = i;
                return edges;
            }
        }
        return 0;
    }

    bool ItemAt(POINT point)
    {
        LVHITTESTINFO hit = {};
        hit.pt = point;
        int index = static_cast<int>(SendMessageW(g_list, LVM_HITTEST, 0, reinterpret_cast<LPARAM>(&hit)));
        return index >= 0 && (hit.flags & LVHT_ONITEM) && !IsItemHidden(index);
    }

    int ContextFenceAt(POINT point)
    {
        bool rolledBody = false;
        int fence = FenceAt(point, &rolledBody);
        if (fence < 0) return -1;
        RECT header = HeaderRect(g_state.Fences[fence]);
        return PtInRect(&header, point) || !ItemAt(point) ? fence : -1;
    }

    POINT ToScreen(POINT client)
    {
        ClientToScreen(g_list, &client);
        return client;
    }

    bool RequestFenceMenu(POINT point)
    {
        int fence = ContextFenceAt(point);
        return fence >= 0 && SendEvent(EventKind::HeaderMenu, fence, FullRect(g_state.Fences[fence]), ToScreen(point));
    }

    void Detach();
    IFolderView* DesktopFolderView();

    std::string ItemIdentity(int index, IFolderView* view)
    {
        if (g_drag != DragMode::None || g_committing || g_state.DiagnosticMode) g_profile.Identities++;
        if (!(GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA))
        {
            UINT id = static_cast<UINT>(SendMessageW(g_list, LVM_MAPINDEXTOID, index, 0));
            return id == UINT_MAX ? std::string{} : std::string(reinterpret_cast<const char*>(&id), sizeof(id));
        }
        // Explorer's owner-data list does not implement LVM_MAPINDEXTOID. Its folder-view PIDLs supply stable identity
        // instead. Confirm the position before associating cached pixels with a PIDL, as in MoveIconsWithFence.
        if (!view) { g_identityFailure = 1; return {}; }
        PITEMID_CHILD item = nullptr;
        if (FAILED(view->Item(index, &item)) || !item) { g_identityFailure = 2; return {}; }
        POINT actual = {}, confirmed = {};
        std::string id;
        if (SendMessageW(g_list, LVM_GETITEMPOSITION, index, reinterpret_cast<LPARAM>(&actual)) &&
            SUCCEEDED(view->GetItemPosition(item, &confirmed)) && actual.x == confirmed.x && actual.y == confirmed.y)
        {
            id.assign(reinterpret_cast<const char*>(item), ILGetSize(item));
            PWSTR name = nullptr;
            if (SUCCEEDED(SHGetNameFromIDList(item, SIGDN_DESKTOPABSOLUTEPARSING, &name)) && name) g_itemKeys[index] = IdentityKey(name);
            CoTaskMemFree(name);
        }
        if (id.empty()) g_identityFailure = 3;
        CoTaskMemFree(item);
        return id;
    }

    bool PrepareIconSurface(HDC dc, bool restore = true) noexcept
    {
        IFolderView* view = nullptr;
        bool ready = false;
        g_renderBusy = true;
        try
        {
            if (g_layered && (GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA)) view = DesktopFolderView();
            ready = g_layered && g_icons.Begin(g_list, dc, [](int index) { return !g_clearOnly && IsItemHidden(index); },
                [view](int index) { return ItemIdentity(index, view); }, g_itemLayoutReusable && !g_iconDragging, true, restore);
            // Item/position/layout messages invalidate this cache. Re-querying owner-data geometry during every paint
            // can invalidate Explorer's list again and keep it repainting after the fence has already stopped moving.
            g_itemLayoutReusable = ready;
            if (ready)
            {
                for (const RECT& uncovered : g_icons.TakeUncoveredRects()) InvalidateRect(g_list, &uncovered, FALSE);
            }
        }
        catch (...) { g_icons.Reset(); }
        if (view) view->Release();
        g_renderBusy = false;
        return ready;
    }

    VOID CALLBACK ControllerEnded(PVOID context, BOOLEAN)
    {
        // Runs on a thread pool thread; the list window's own thread does the detaching.
        const auto& watch = *static_cast<const ControllerWatch*>(context);
        PostMessageW(watch.List, g_detachMessage, watch.Token, 0);
    }

    LRESULT CALLBACK DefViewProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == WM_WINDOWPOSCHANGED && g_attached && g_layered)
        {
            LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
            if (!g_renderBusy && (g_backdrop.BehindView() || DesktopBackdrop::CanSitBehindView(g_defView))) UpdateDesktopBackdrop();
            return result;
        }
        if (message == WM_PAINT && (g_paintBatchDepth || g_framePosted))
        {
            ValidateRect(hwnd, nullptr); g_paintDeferred = true; g_profile.SuppressedPaints++; return 0;
        }
        if (message == WM_NOTIFY)
        {
            auto header = reinterpret_cast<NMHDR*>(lParam);
            if (header->hwndFrom == g_list && header->code == LVN_ITEMCHANGED)
            {
                auto change = reinterpret_cast<NMLISTVIEW*>(lParam);
                if ((change->uChanged & LVIF_STATE) && ((change->uNewState ^ change->uOldState) & (LVIS_FOCUSED | LVIS_SELECTED)))
                {
                    // Focusing or selecting an item can unwrap a multi-line label and expand LVIR_BOUNDS.
                    g_itemLayoutReusable = false;
                }
                // Follow keyboard focus, not every newly selected item in a Ctrl+A selection batch.
                if ((change->uChanged & LVIF_STATE) && (change->uNewState & LVIS_FOCUSED) && !(change->uOldState & LVIS_FOCUSED))
                {
                    auto key = g_itemKeys.find(change->iItem);
                    if (key != g_itemKeys.end()) PostMessageW(g_list, RevealItemMessage(), g_token, static_cast<LPARAM>(key->second));
                    else if (g_state.OwnerCount > 0) PostMessageW(g_list, RevealItemIndexMessage(), g_token, static_cast<LPARAM>(change->iItem));
                }
            }
            if (header->hwndFrom == g_list && header->code == NM_CUSTOMDRAW)
            {
                auto draw = reinterpret_cast<NMLVCUSTOMDRAW*>(lParam);
                if (g_capturingDragIcons && g_currentListMessage == WM_PRINTCLIENT)
                {
                    if (draw->nmcd.dwDrawStage == CDDS_PREPAINT)
                        return DefSubclassProc(hwnd, message, wParam, lParam) | CDRF_NOTIFYITEMDRAW;
                    if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT)
                    {
                        int index = static_cast<int>(draw->nmcd.dwItemSpec);
                        if (g_state.OwnerCount && ItemOwner(index) != g_dragFence) return CDRF_SKIPDEFAULT;
                    }
                    return DefSubclassProc(hwnd, message, wParam, lParam);
                }
                if (draw->nmcd.dwDrawStage == CDDS_PREPAINT)
                {
                    // Explorer can pump another complete paint while its owner handles a notification or a shell
                    // query. Both passes use the same retained surface. Only the outer pass may prepare/compose it:
                    // completing a nested pass would otherwise consume the outer pass's post-paint notification.
                    if (g_drawDepth)
                    {
                        g_drawDepth++;
                        g_profile.NestedPaints++;
                        g_profile.MaxDrawDepth = max(g_profile.MaxDrawDepth, static_cast<int>(g_drawDepth));
                        LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                        LRESULT itemFlag = (!g_passthrough || AnyHiding()) ? CDRF_NOTIFYITEMDRAW : 0;
                        return result | itemFlag | CDRF_NOTIFYPOSTPAINT;
                    }
                    if (PassThroughIconPaints())
                    {
                        if (!g_backdrop.EnsureZOrder(g_defView)) UpdateDesktopBackdrop();
                    }
                    if (PassThroughIconPaints())
                    {
                        g_drawDepth = 1; g_passthrough = true; g_buffering = false; g_replaying = false; g_capturing = false;
                        g_beginFrames++;
                        LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                        return result | CDRF_NOTIFYPOSTPAINT | (AnyHiding() ? CDRF_NOTIFYITEMDRAW : 0);
                    }
                    if (ObserveIconPaints())
                    {
                        g_drawDepth = 1; g_passthrough = false; g_buffering = false; g_replaying = false;
                        g_beginFrames++;
                        g_capturing = PrepareIconSurface(draw->nmcd.hdc, false);
                        LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                        return result | CDRF_NOTIFYITEMDRAW | CDRF_NOTIFYPOSTPAINT;
                    }
                    bool samePaint = g_currentPaintSerial && g_currentPaintSerial == g_composedPaintSerial;
                    if (g_layered && g_currentListMessage == WM_PAINT && g_itemLayoutReusable && !g_needsWakePaint &&
                        (samePaint || (!g_forceFrame && g_lastFrame && Ticks() - g_lastFrame < Frequency() / 60)))
                    {
                        LONGLONG replay = Ticks();
                        bool presented = g_icons.Present(draw->nmcd.hdc);
                        Record(g_profile.Replay, replay);
                        if (presented)
                        {
                            if (g_icons.LastPresentCached) g_profile.DirectReplays++;
                            // Retain Explorer's control-level drawing lifecycle even when the pixels are cached.
                            // SKIPDEFAULT belongs to ITEMPREPAINT; skipping the entire control omits its completion
                            // and can leave the desktop's transparent target with icons but no fence backgrounds.
                            g_buffering = false; g_passthrough = false; g_replaying = true; g_drawDepth = 1;
                            if (!g_framePending) { g_framePending = true; SetTimer(g_list, FrameTimer, 17, nullptr); }
                            LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                            return result | CDRF_NOTIFYITEMDRAW | CDRF_NOTIFYPOSTPAINT;
                        }
                    }
                    g_paintStarted = g_drag != DragMode::None || g_committing || g_state.DiagnosticMode ? Ticks() : 0;
                    g_beginFrames++;
                    g_capturing = false;
                    g_passthrough = false;
                    g_replaying = false;
                    g_drawDepth = 1;
                    g_buffering = PrepareIconSurface(draw->nmcd.hdc);
                    if (g_buffering) g_bufferedFrames++;
                    if (!g_layered && !g_clearOnly) PaintFences(draw->nmcd.hdc);
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_lastDrawResult = static_cast<int>(result);
                    // Always request completion so a failed surface allocation or classic rendering also balances
                    // the nesting depth. Item notifications remain optional on the unbuffered path.
                    return result | CDRF_NOTIFYPOSTPAINT | ((g_buffering || (AnyHiding() && !g_clearOnly)) ? CDRF_NOTIFYITEMDRAW : 0);
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT && g_drawDepth > 1)
                {
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_drawDepth--;
                    return result;
                }
                if (g_renderBusy) return DefSubclassProc(hwnd, message, wParam, lParam);
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT && g_passthrough)
                {
                    if (AnyHiding() && IsItemHidden(static_cast<int>(draw->nmcd.dwItemSpec))) return CDRF_SKIPDEFAULT;
                    return DefSubclassProc(hwnd, message, wParam, lParam);
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT && g_passthrough)
                {
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_passthrough = false; g_drawDepth = 0;
                    g_endFrames++; g_observedFrames++;
                    g_needsWakePaint = false; g_forceFrame = false;
                    g_lastFrame = Ticks();
                    g_composedPaintSerial = g_currentPaintSerial;
                    if (g_framePending) { KillTimer(g_list, FrameTimer); g_framePending = false; }
                    CompletePreviewTransition(true);
                    return result;
                }
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT && g_capturing)
                {
                    // Explorer may redraw just a changed glyph or a shorter label without erasing the previous
                    // transparent item. Clear only this item's dirty region before its owner draws, otherwise those
                    // old pixels enter the retained icon cache and reappear beside the new glyph after OLED wake.
                    g_icons.BeforeItem(static_cast<int>(draw->nmcd.dwItemSpec), draw->nmcd.hdc);
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    if (result & CDRF_SKIPDEFAULT) g_icons.CaptureItem(static_cast<int>(draw->nmcd.dwItemSpec), draw->nmcd.hdc);
                    return result | CDRF_NOTIFYPOSTPAINT;
                }
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPOSTPAINT && g_capturing)
                {
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_icons.CaptureItem(static_cast<int>(draw->nmcd.dwItemSpec), draw->nmcd.hdc);
                    return result;
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT && g_capturing)
                {
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_renderBusy = true;
                    try { g_icons.FinishCapture(); } catch (...) { g_icons.Reset(); }
                    UpdateDesktopBackdrop();
                    g_renderBusy = false; g_capturing = false; g_drawDepth = 0;
                    g_endFrames++; g_observedFrames++;
                    g_lastFrame = Ticks(); g_forceFrame = false;
                    g_composedPaintSerial = g_currentPaintSerial;
                    if (g_framePending) { KillTimer(g_list, FrameTimer); g_framePending = false; }
                    CompletePreviewTransition(true);
                    return result;
                }
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT && g_replaying)
                {
                    DefSubclassProc(hwnd, message, wParam, lParam);
                    return CDRF_SKIPDEFAULT;
                }
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT && g_buffering)
                    g_icons.BeforeItem(static_cast<int>(draw->nmcd.dwItemSpec), draw->nmcd.hdc);
                if (draw->nmcd.dwDrawStage == CDDS_ITEMPREPAINT && !g_clearOnly && AnyHiding() && IsItemHidden(static_cast<int>(draw->nmcd.dwItemSpec)))
                {
                    return CDRF_SKIPDEFAULT;
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT && g_replaying)
                {
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    // Present after the control and its owner have finished with the target, just as on a full frame.
                    if (!g_icons.Present(draw->nmcd.hdc)) QueueFrame();
                    g_replaying = false; g_drawDepth = 0;
                    return result;
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT && g_buffering)
                {
                    g_endFrames++;
                    LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                    g_renderBusy = true;
                    bool paintedFencesOnDefView = !g_clearOnly && !g_backdrop.Ready();
                    bool recoveredBehind = false;
                    try
                    {
                        g_icons.End(draw->nmcd.hdc, [](HDC dc) { if (!g_clearOnly && !g_backdrop.Ready()) PaintFences(dc); },
                            static_cast<BYTE>(g_clearOnly ? 255 : g_state.PresentationOpacity), g_backdrop.Ready() ? std::vector<RECT>{} : FrameAreas());
                        g_iconUploads++;
                        if (paintedFencesOnDefView) g_surfaceDirty = true;
                        UpdateDesktopBackdrop();
                        recoveredBehind = g_backdrop.Ready() && g_backdrop.BehindView();
                        if (recoveredBehind)
                        {
                            if (g_state.PresentationOpacity < 255 || paintedFencesOnDefView) g_surfaceDirty = true;
                            else if (!g_clearOnly)
                            {
                                g_surfaceDirty = false;
                                g_icons.Reset();
                                g_itemLayoutReusable = false;
                            }
                        }
                    }
                    catch (...) { g_icons.Reset(); }
                    g_renderBusy = false;
                    g_buffering = false;
                    g_drawDepth = 0;
                    if (g_paintStarted) { Record(g_profile.Paint, g_paintStarted); g_paintStarted = 0; }
                    g_needsWakePaint = false;
                    g_lastFrame = Ticks(); g_forceFrame = false;
                    g_composedPaintSerial = g_currentPaintSerial;
                    if (g_framePending) { KillTimer(g_list, FrameTimer); g_framePending = false; }
                    CompletePreviewTransition(true);
                    if (paintedFencesOnDefView && recoveredBehind && g_state.PresentationOpacity == 255 && !g_clearOnly)
                        ResetDirtySurfaceForNativePassThrough();
                    return result;
                }
                if (draw->nmcd.dwDrawStage == CDDS_POSTPAINT) g_drawDepth = 0;
            }
            // Explorer runs the whole icon drag inside its handling of this notification and positions the icons through
            // an internal interface, not through window messages. Nax-Folders learns which icons the user drags (their
            // positions now) and when the drag is over, so only those icons can join or leave fences.
            if (header->hwndFrom == g_list && (header->code == LVN_BEGINDRAG || header->code == LVN_BEGINRDRAG))
            {
                // Each drag has a number, so a late message about an earlier drag is recognized. The dragged icons are
                // reported before the drag and, still selected, after the drop with their new positions; Nax-Folders
                // matches the latter against a fresh reading. If neither list arrives, it falls back to every moved icon.
                int sequence = ++g_dragSequence;
                RECT number = { sequence, static_cast<LONG>(g_instanceId), 0, 0 };
                std::vector<POINT> positions;
                bool complete = SelectedPositions(positions);
                if (!SendEvent(EventKind::DragStarted, complete ? 0 : 1, number, POINT{}, positions, 500)) PostDrag(DragBegan, sequence);
                g_iconDragging = true;
                LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                g_iconDragging = false;
                g_itemLayoutReusable = false;
                QueueFrame();
                complete = SelectedPositions(positions);
                if (g_attached && !SendEvent(EventKind::IconsDragged, complete ? 0 : 1, number, POINT{}, positions, 500)) PostDrag(DragEnded, sequence);
                return result;
            }
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    // While a fence is dragged or resized, only a light preview window follows the mouse. Repainting the fence and every
    // icon in it on each mouse move made the desktop lag; the fence itself is repainted once, when the mouse is released.
    void HideGhost()
    {
        if (g_ghost) ShowWindow(g_ghost, SW_HIDE);
    }

    void CompletePreviewTransition(bool completedFrame)
    {
        // The preview covers the drop until the final native icon plane and backdrop are both ready.
        // Hiding it from EndDrag exposed the old/empty target for one or two compositor frames.
        if (!g_previewRetiring) return;
        g_previewRetireAttempts++;
        g_previewRetireBlocked = (g_needsWakePaint ? 1 : 0) | (g_framePosted ? 2 : 0) |
            (g_paintBatchDepth ? 4 : 0) | (g_drawDepth ? 8 : 0);
        // A new invalidation may be queued while Explorer draws. It does not undo the frame just presented.
        // Only a call outside paint completion must wait for that queued frame.
        if (g_previewRetireBlocked & (completedFrame ? ~2 : ~0)) return;
        HideGhost();
        g_previewRetiring = false;
        g_previewRetired++;
        KillTimer(g_list, PreviewRetireTimer);
        g_dragIcons.reset();
    }

    void DestroyGhost()
    {
        if (g_ghost) DestroyWindow(g_ghost);
        g_ghost = nullptr;
        g_previewRetiring = false;
        KillTimer(g_list, PreviewRetireTimer);
        g_dragIcons.reset();
    }

    // Draws the fence's background and title into the preview window; needed only when its size changes.
    void RenderGhost(const RECT& client)
    {
        int width = client.right - client.left, height = client.bottom - client.top;
        if (width <= 0 || height <= 0) return;
        if (!g_ghost)
        {
            WNDCLASSEXW windowClass = { sizeof(windowClass) };
            windowClass.lpfnWndProc = DefWindowProcW;
            windowClass.hInstance = g_instance;
            windowClass.lpszClassName = L"NaxFoldersDragPreview";
            RegisterClassExW(&windowClass);
            g_ghost = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, windowClass.lpszClassName, L"", WS_POPUP,
                0, 0, 0, 0, GetAncestor(g_list, GA_ROOT), nullptr, g_instance, nullptr);
            if (!g_ghost) return;
        }
        BITMAPINFO info = {};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        void* bits = nullptr;
        HDC screen = GetDC(nullptr);
        HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        if (!bitmap)
        {
            ReleaseDC(nullptr, screen);
            return;
        }
        HDC memory = CreateCompatibleDC(screen);
        HGDIOBJ old = SelectObject(memory, bitmap);
        const SharedFence& fence = g_state.Fences[g_dragFence];
        RECT local = { 0, 0, width, height };
        RECT header = { 0, 0, width, min(height, g_state.HeaderHeight) };
        RECT shown = fence.RolledUp ? header : local;
        int diameter = min(12, min(shown.right - shown.left, shown.bottom - shown.top) / 2);
        int saved = SaveDC(memory);
        HRGN clip = diameter >= 4 ? CreateRoundRectRgn(shown.left, shown.top, shown.right + 1, shown.bottom + 1, diameter, diameter) : nullptr;
        if (clip) ExtSelectClipRgn(memory, clip, RGN_AND);
        CopyArgb(memory, shown, fence.BodyArgb);
        FillArgb(memory, header, fence.HeaderArgb);
        DrawTitle(memory, TitleRectForHeader(header), fence.Title, fence.TextArgb);
        DrawHeaderChevron(memory, header, fence.RolledUp != 0, fence.TextArgb);
        if (g_dragIcons && !fence.RolledUp)
        {
            BLENDFUNCTION iconBlend = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
            AlphaBlend(memory, 0, 0, min(width, g_dragIcons->Width), min(height, g_dragIcons->Height), g_dragIcons->Dc, 0, 0,
                min(width, g_dragIcons->Width), min(height, g_dragIcons->Height), iconBlend);
        }
        RestoreDC(memory, saved);
        if (clip) DeleteObject(clip);
        DrawRoundedBorder(memory, shown, max(2, diameter), 0x28FFFFFF);
        POINT position = ToScreen(POINT{ client.left, client.top });
        SIZE size = { width, height };
        POINT source = {};
        BLENDFUNCTION blend = { AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        g_previewError = UpdateLayeredWindow(g_ghost, screen, &position, &size, memory, &source, 0, &blend, ULW_ALPHA) ? 0 : static_cast<int>(GetLastError());
        SelectObject(memory, old);
        DeleteDC(memory);
        DeleteObject(bitmap);
        ReleaseDC(nullptr, screen);
        g_ghostSize = size;
        bool wasVisible = IsWindowVisible(g_ghost) != FALSE;
        ShowWindow(g_ghost, SW_SHOWNOACTIVATE);
        if (!wasVisible)
        {
            // A newly shown popup goes above every normal window. The preview belongs directly above the desktop, so it
            // never covers an application window that overlaps the fence.
            HWND desktop = GetAncestor(g_list, GA_ROOT);
            HWND above = desktop ? GetWindow(desktop, GW_HWNDPREV) : nullptr;
            if (above && above != g_ghost)
                SetWindowPos(g_ghost, above, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
    }

    void ShowGhost(const RECT& client)
    {
        Measure measured{g_profile.Preview};
        LONGLONG now = Ticks();
        if (g_profile.LastPreview) g_profile.MaxPreviewGapUs = max(g_profile.MaxPreviewGapUs, Microseconds(now - g_profile.LastPreview));
        g_profile.LastPreview = now;
        SharedFence& fence = g_state.Fences[g_dragFence];
        RECT shown = client;
        if (fence.RolledUp) shown.bottom = shown.top + g_state.HeaderHeight;
        SIZE size = { shown.right - shown.left, shown.bottom - shown.top };
        if (!g_ghost || size.cx != g_ghostSize.cx || size.cy != g_ghostSize.cy || !IsWindowVisible(g_ghost))
        {
            RenderGhost(shown);
            return;
        }
        POINT position = ToScreen(POINT{ shown.left, shown.top });
        // Position-only layered updates retain the existing bitmap without repainting uncovered desktop regions.
        g_previewError = UpdateLayeredWindow(g_ghost, nullptr, &position, nullptr, nullptr, nullptr, 0, nullptr, 0)
            ? 0 : static_cast<int>(GetLastError());
    }

    // Kept on Explorer's desktop thread. Resolve it once through ShellWindows, outside paint notifications.
    IFolderView* DesktopFolderView()
    {
        if (!g_folderView) return nullptr;
        g_folderView->AddRef();
        return g_folderView;
    }

    IFolderView* OpenDesktopFolderView()
    {
        IShellWindows* windows = nullptr;
        if (FAILED(CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&windows)))) return nullptr;
        VARIANT location = {}, root = {};
        location.vt = VT_I4;
        location.lVal = CSIDL_DESKTOP;
        long window = 0;
        IDispatch* dispatch = nullptr;
        HRESULT found = windows->FindWindowSW(&location, &root, SWC_DESKTOP, &window, SWFO_NEEDDISPATCH, &dispatch);
        windows->Release();
        if (FAILED(found) || !dispatch) return nullptr;
        IServiceProvider* provider = nullptr;
        dispatch->QueryInterface(IID_PPV_ARGS(&provider));
        dispatch->Release();
        if (!provider) return nullptr;
        IShellBrowser* browser = nullptr;
        provider->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(&browser));
        provider->Release();
        if (!browser) return nullptr;
        IShellView* view = nullptr;
        browser->QueryActiveShellView(&view);
        browser->Release();
        if (!view) return nullptr;
        IFolderView* folderView = nullptr;
        view->QueryInterface(IID_PPV_ARGS(&folderView));
        view->Release();
        return folderView;
    }

    // Moves the icons that lie in a fence body along with the fence, inside Explorer and therefore at once. Nax-Folders
    // then places them exactly on their slots; without this, they would follow only after its round trip through Explorer.
    unsigned long long IdentityKey(const wchar_t* value);
    int OwnerIndexOfKey(unsigned long long key)
    {
        for (int i = 0; i < g_state.OwnerCount && i < MaxOwners; i++) if (g_state.Owners[i].Key == key) return i;
        return -1;
    }
    int OwnerOfKey(unsigned long long key)
    {
        int index = OwnerIndexOfKey(key);
        return index < 0 ? -1 : g_state.Owners[index].Fence;
    }

    void MoveIconsWithFence(int fence, const RECT& from, int dx, int dy)
    {
        LONGLONG enumeration = Ticks();
        if (dx == 0 && dy == 0) return;
        RECT body = from;
        body.top = min(body.bottom, body.top + g_state.HeaderHeight);
        IFolderView* view = DesktopFolderView();
        if (!view) return;
        ShellCall call;
        bool batch = StartPaintBatch(true);
        struct Finish { bool Active; ~Finish() { if (Active) EndPaintBatch(); } } finish{batch};
        std::vector<PITEMID_CHILD> items;
        std::vector<POINT> targets;
        int count = 0;
        view->ItemCount(SVGIO_ALLVIEW, &count);
        count = (std::clamp)(count, 0, 4096);
        for (int index = 0; index < count; index++)
        {
            POINT position = {};
            PITEMID_CHILD item = nullptr;
            if (FAILED(view->Item(index, &item)) || !item) continue;
            if (FAILED(view->GetItemPosition(item, &position)) || position.x <= -20000)
            {
                CoTaskMemFree(item);
                continue;
            }
            if (g_state.OwnerCount)
            {
                PWSTR name = nullptr;
                HRESULT named = SHGetNameFromIDList(item, SIGDN_DESKTOPABSOLUTEPARSING, &name);
                bool owned = SUCCEEDED(named) && name && OwnerOfKey(IdentityKey(name)) == fence;
                CoTaskMemFree(name);
                if (!owned) { CoTaskMemFree(item); continue; }
            }
            else
            {
                POINT center = {position.x, position.y + max(16, g_state.CellHeight) / 2};
                if (!PtInRect(&body, center)) { CoTaskMemFree(item); continue; }
            }
            items.push_back(item);
            targets.push_back({ position.x + dx, position.y + dy });
        }
        g_profile.EnumerateUs = Microseconds(Ticks() - enumeration);
        g_profile.MovedItems = static_cast<int>(items.size());
        LONGLONG positioning = Ticks();
        if (!items.empty())
        {
            view->SelectAndPositionItems(static_cast<UINT>(items.size()), const_cast<PCUITEMID_CHILD*>(items.data()), targets.data(), SVSI_POSITIONITEM);
        }
        g_profile.PositionUs = Microseconds(Ticks() - positioning);
        for (PITEMID_CHILD item : items) CoTaskMemFree(item);
        view->Release();
    }

    RECT MonitorWorkArea(const RECT& rect)
    {
        POINT probe = { (rect.left + rect.right) / 2, rect.top + 10 };
        ClientToScreen(g_list, &probe);
        MONITORINFO monitor = { sizeof(monitor) };
        RECT area = {};
        if (GetMonitorInfoW(MonitorFromPoint(probe, MONITOR_DEFAULTTONEAREST), &monitor))
        {
            area = monitor.rcWork;
            MapWindowPoints(nullptr, g_list, reinterpret_cast<POINT*>(&area), 2);
        }
        else GetClientRect(g_list, &area);
        return area;
    }

    void SnapMove(RECT& rect);

    unsigned long long IdentityKey(const wchar_t* value)
    {
        unsigned long long hash = 14695981039346656037ULL;
        for (; *value; value++)
        {
            hash = (hash ^ static_cast<BYTE>(*value)) * 1099511628211ULL;
            hash = (hash ^ static_cast<BYTE>(*value >> 8)) * 1099511628211ULL;
        }
        return hash;
    }

    void EnsureItemKeys(bool suppressQueue)
    {
        if (g_ensuringItemKeys || !g_itemKeys.empty() || !g_state.OwnerCount || g_renderBusy) return;
        if (!(GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA)) return;
        IFolderView* view = DesktopFolderView();
        if (!view) return;
        g_ensuringItemKeys = true;
        struct ResetGuard { ~ResetGuard() { g_ensuringItemKeys = false; } } guard;
        struct Release { IFolderView* View; ~Release() { View->Release(); } } release{view};
        ShellCall call;
        bool batch = StartPaintBatch();
        struct Finish
        {
            bool Active;
            bool SuppressQueue;
            ~Finish()
            {
                if (!Active) return;
                if (SuppressQueue && g_paintBatchDepth == 1) g_paintDeferred = false;
                EndPaintBatch();
            }
        } finish{batch, suppressQueue};
        int count = 0;
        if (FAILED(view->ItemCount(SVGIO_ALLVIEW, &count)) || count <= 0) return;
        count = (std::clamp)(count, 0, 4096);
        std::unordered_map<int, unsigned long long> keys;
        keys.reserve(static_cast<size_t>(count));
        for (int index = 0; index < count; index++)
        {
            PITEMID_CHILD item = nullptr;
            if (FAILED(view->Item(index, &item)) || !item) continue;
            PWSTR name = nullptr;
            HRESULT named = SHGetNameFromIDList(item, SIGDN_DESKTOPABSOLUTEPARSING, &name);
            CoTaskMemFree(item);
            if (SUCCEEDED(named) && name) keys[index] = IdentityKey(name);
            CoTaskMemFree(name);
        }
        if (!keys.empty()) g_itemKeys = std::move(keys);
    }

    bool SendPositionsSnapshot(int request = -1)
    {
        // A local reference: these calls can pump messages, and a detach meanwhile releases the global view.
        IFolderView* folderView = DesktopFolderView();
        if (!folderView) return false;
        struct Release { IFolderView* View; ~Release() { View->Release(); } } release{folderView};
        ShellCall call;
        bool batch = StartPaintBatch();
        struct Finish { bool Active; ~Finish() { if (Active) EndPaintBatch(); } } finish{batch};
        int count = 0;
        if (FAILED(folderView->ItemCount(SVGIO_ALLVIEW, &count)) || count < 0 || count > MaxDraggedPoints / 2) return false;
        POINT spacing = {};
        if (FAILED(folderView->GetSpacing(&spacing))) return false;
        std::vector<POINT> points;
        std::unordered_map<int, unsigned long long> keys;
        keys.reserve(static_cast<size_t>(count));
        for (int index = 0; index < count; index++)
        {
            PITEMID_CHILD item = nullptr;
            if (FAILED(folderView->Item(index, &item)) || !item) return false;
            PWSTR name = nullptr; POINT position = {};
            HRESULT named = SHGetNameFromIDList(item, SIGDN_DESKTOPABSOLUTEPARSING, &name);
            HRESULT located = folderView->GetItemPosition(item, &position);
            CoTaskMemFree(item);
            if (FAILED(named) || !name || FAILED(located)) { CoTaskMemFree(name); return false; }
            unsigned long long key = IdentityKey(name); CoTaskMemFree(name);
            keys[index] = key;
            points.push_back({ static_cast<LONG>(key), static_cast<LONG>(key >> 32) });
            points.push_back(position);
        }
        g_itemKeys = std::move(keys);
        DWORD flags = 0; int iconSize = 32;
        IFolderView2* view = nullptr;
        if (SUCCEEDED(folderView->QueryInterface(IID_PPV_ARGS(&view))))
        {
            FOLDERVIEWMODE mode = FVM_AUTO;
            view->GetCurrentFolderFlags(&flags); view->GetViewModeAndIconSize(&mode, &iconSize); view->Release();
        }
        // Bottom bit 0: Explorer aligns icons to its grid. Bit 1: Explorer arranges the icons by itself.
        int arrangement = ((flags & FWF_SNAPTOGRID) ? 1 : 0) | (folderView->GetAutoArrange() == S_OK ? 2 : 0);
        return SendEvent(EventKind::PositionsSnapshot, request, RECT{ count, spacing.x, spacing.y, arrangement },
            POINT{iconSize, static_cast<LONG>(g_instanceId)}, points);
    }

    struct PositionedItems
    {
        std::vector<PITEMID_CHILD> Items;
        std::vector<POINT> Points;
        ~PositionedItems() { for (auto item : Items) CoTaskMemFree(item); }
    };

    bool PositionViewport(int fence)
    {
        ShellCall call;
        bool batch = StartPaintBatch(true);
        struct Finish { bool Active; ~Finish() { if (Active) EndPaintBatch(); } } finish{batch};
        PositionedItems moved;
        int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
        if (count < 0 || count > 4096) return false;
        // The private control in regression tests uses its stable list IDs. Explorer uses its own PIDLs and receives
        // one positioning transaction, including items outside the viewport. No files are moved or renamed.
        bool ownerData = (GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA) != 0;
        IFolderView* view = DesktopFolderView();
        struct Release { IFolderView* View; ~Release() { if (View) View->Release(); } } release{view};
        if (ownerData && !view) return false;
        for (int index = 0; index < count; index++)
        {
            PITEMID_CHILD item = nullptr;
            unsigned long long key = 0;
            if (view)
            {
                if (FAILED(view->Item(index, &item)) || !item) continue;
                PWSTR name = nullptr;
                HRESULT named = SHGetNameFromIDList(item, SIGDN_DESKTOPABSOLUTEPARSING, &name);
                if (SUCCEEDED(named) && name) key = IdentityKey(name);
                CoTaskMemFree(name);
            }
            else key = static_cast<unsigned int>(SendMessageW(g_list, LVM_MAPINDEXTOID, index, 0));
            int owner = OwnerIndexOfKey(key);
            if (owner < 0 || g_state.Owners[owner].Fence != fence || g_state.Owners[owner].Order < 0)
            { CoTaskMemFree(item); continue; }
            POINT target = ViewportPosition(g_state, owner), actual = {};
            if (view) view->GetItemPosition(item, &actual);
            else SendMessageW(g_list, LVM_GETITEMPOSITION, index, reinterpret_cast<LPARAM>(&actual));
            if (actual.x == target.x && actual.y == target.y) { CoTaskMemFree(item); continue; }
            if (view) { moved.Items.push_back(item); moved.Points.push_back(target); }
            else SendMessageW(g_list, LVM_SETITEMPOSITION32, index, reinterpret_cast<LPARAM>(&target));
        }
        if (!moved.Items.empty() && FAILED(view->SelectAndPositionItems(static_cast<UINT>(moved.Items.size()),
            const_cast<PCUITEMID_CHILD*>(moved.Items.data()), moved.Points.data(), SVSI_POSITIONITEM))) return false;
        g_itemLayoutReusable = false;
        g_forceFrame = true;
        QueueFrame();
        return true;
    }

    bool ScrollFence(int fence, int row)
    {
        if (fence < 0 || fence >= g_state.Count || g_drag != DragMode::None || g_iconDragging) return false;
        ShellCall transaction;
        if (!IsShown(g_state.Fences[fence]) || IsRolled(g_state.Fences[fence])) return false;
        auto current = g_state.Fences[fence];
        row = (std::clamp)(row, 0, MaximumScrollRow(current));
        if (row == current.ScrollRow) return true;
        int previous = current.ScrollRow;
        g_state.Fences[fence].ScrollRow = row;
        try { if (!PositionViewport(fence)) { g_state.Fences[fence].ScrollRow = previous; return false; } }
        catch (...) { g_state.Fences[fence].ScrollRow = previous; QueueFrame(); return false; }
        UpdateDesktopBackdrop();
        SendPositionsSnapshot();
        Notify(EventKind::ScrollChanged, fence, RECT{row, static_cast<LONG>(g_instanceId), 0, 0});
        ForgetArea(FullRect(current));
        return true;
    }

    bool WheelScroll(POINT point, int delta)
    {
        bool rolled = false;
        int fence = FenceAt(point, &rolled);
        if (fence < 0 || IsRolled(g_state.Fences[fence]) || MaximumScrollRow(g_state.Fences[fence]) == 0) return false;
        if (g_wheelFence != fence) { g_wheelFence = fence; g_wheelRemainder = 0; }
        g_wheelRemainder += delta;
        int notches = g_wheelRemainder / WHEEL_DELTA;
        g_wheelRemainder %= WHEEL_DELTA;
        UINT lines = 3;
        SystemParametersInfoW(SPI_GETWHEELSCROLLLINES, 0, &lines, 0);
        int rows = lines == WHEEL_PAGESCROLL ? g_state.Fences[fence].VisibleRows : (std::max)(1, static_cast<int>((std::min)(lines, 100U)));
        if (notches) ScrollFence(fence, g_state.Fences[fence].ScrollRow - notches * rows);
        return true;
    }

    void RevealItem(unsigned long long key)
    {
        int owner = OwnerIndexOfKey(key);
        if (owner < 0) return;
        int fence = g_state.Owners[owner].Fence;
        if (fence < 0 || fence >= g_state.Count) return;
        const auto& current = g_state.Fences[fence];
        int row = g_state.Owners[owner].Order / max(1, current.Columns);
        if (row < current.ScrollRow) ScrollFence(fence, row);
        else if (row >= current.ScrollRow + current.VisibleRows) ScrollFence(fence, row - current.VisibleRows + 1);
    }

    bool RestoreParkedIcons()
    {
        IFolderView* view = DesktopFolderView();
        if (!view) return false;
        struct Release { IFolderView* View; ~Release() { View->Release(); } } release{view};
        ShellCall call;
        bool batch = StartPaintBatch(true);
        struct Finish { bool Active; ~Finish() { if (Active) EndPaintBatch(); } } finish{batch};
        PositionedItems parked;
        std::vector<POINT> occupied;
        int count = 0;
        if (FAILED(view->ItemCount(SVGIO_ALLVIEW, &count)) || count < 0) return false;
        for (int index = 0; index < count; index++)
        {
            PITEMID_CHILD item = nullptr; POINT point = {};
            if (FAILED(view->Item(index, &item)) || !item) continue;
            if (FAILED(view->GetItemPosition(item, &point))) { CoTaskMemFree(item); continue; }
            if (IsParkedPosition(point)) parked.Items.push_back(item);
            else { occupied.push_back(point); CoTaskMemFree(item); }
        }
        if (parked.Items.empty()) return false;
        RECT area = {}; GetClientRect(g_list, &area);
        parked.Points = FreeCells(occupied, parked.Items.size(), area, g_state.GridOriginX, g_state.GridOriginY,
            (std::clamp)(g_state.CellWidth, 40, 512), (std::clamp)(g_state.CellHeight, 40, 512), g_state.AnchorInset);
        if (!parked.Items.empty()) view->SelectAndPositionItems(static_cast<UINT>(parked.Items.size()),
            const_cast<PCUITEMID_CHILD*>(parked.Items.data()), parked.Points.data(), SVSI_POSITIONITEM);
        return true;
    }

    void EndDrag(bool commit)
    {
        if (g_drag == DragMode::None) return;
        Measure measured{g_profile.Commit};
        g_committing = true;
        struct FinishCommit { ~FinishCommit() { g_committing = false; } } finish;
        int fence = g_dragFence;
        DragMode mode = g_drag;
        g_drag = DragMode::None;
        KillTimer(g_list, PreviewTimer);
        g_previewTimerPending = false;
        bool replacedSource = g_previewActive;
        g_previewActive = false;
        if (!replacedSource && EqualRect(&g_dragRect, &g_dragOriginal))
        {
            // Press/release or an edge-snapped no-op never replaced any desktop pixels.
            if (GetCapture() == g_list) ReleaseCapture();
            g_dragIcons.reset(); g_dragFence = -1;
            if (g_stateDeferred) PostMessageW(g_list, g_stateMessage, g_token, 0);
            g_stateDeferred = false;
            return;
        }
        g_itemLayoutReusable = false;
        if (!PassThroughIconPaints()) g_needsWakePaint = true;
        if (GetCapture() == g_list) ReleaseCapture();
        if (commit && mode == DragMode::Move) SnapMove(g_dragRect);
        if (commit && mode == DragMode::Resize && !g_state.AlignToGrid && g_state.CellWidth >= 16 && g_state.CellHeight >= 16)
        {
            RECT before = g_dragRect, area = MonitorWorkArea(before);
            g_dragRect = FitViewportSize(g_state, g_state.Fences[fence], before, area);
            int width = g_dragRect.right - g_dragRect.left, height = g_dragRect.bottom - g_dragRect.top;
            if (g_dragEdges & EdgeLeft) { g_dragRect.left = max(area.left, before.right - width); g_dragRect.right = g_dragRect.left + width; }
            if (g_dragEdges & EdgeTop) { g_dragRect.top = max(area.top, before.bottom - height); g_dragRect.bottom = g_dragRect.top + height; }
        }
        g_previewRetiring = g_ghost && IsWindowVisible(g_ghost);
        if (g_previewRetiring)
        {
            ShowGhost(commit ? g_dragRect : g_dragOriginal);
            // Explorer can keep redraw disabled for its asynchronous position transaction after the COM call returns.
            // The completed paint still retires this preview immediately. Give that normal shell work time to finish
            // before the failure fallback removes it; the old 250 ms limit exposed an empty target just before it drew.
            SetTimer(g_list, PreviewRetireTimer, 1000, nullptr);
        }
        else g_dragIcons.reset();
        if (!commit || EqualRect(&g_dragRect, &g_dragOriginal))
        {
            UpdateDesktopBackdrop();
            g_dragFence = -1;
            g_forceFrame = true;
            QueueFrame();
            ForgetArea(g_dragOriginal);
            if (g_previewRetiring)
            {
                PaintTransitionFrame();
            }
            if (g_stateDeferred) PostMessageW(g_list, g_stateMessage, g_token, 0);
            g_stateDeferred = false;
            return;
        }
        // Show the fence at its new place at once; Nax-Folders then snaps it to the icon grid and moves its icons.
        SharedFence& current = g_state.Fences[fence];
        if (mode == DragMode::Move && !current.RolledUp) MoveIconsWithFence(fence, g_dragOriginal, g_dragRect.left - g_dragOriginal.left, g_dragRect.top - g_dragOriginal.top);
        current.Left = g_dragRect.left;
        current.Top = g_dragRect.top;
        current.Right = g_dragRect.right;
        current.Bottom = g_dragRect.bottom;
        current.SlotLeft += g_dragRect.left - g_dragOriginal.left;
        current.SlotTop += g_dragRect.top - g_dragOriginal.top;
        if (mode == DragMode::Resize && !g_state.AlignToGrid && g_state.CellWidth >= 16 && g_state.CellHeight >= 16)
        {
            current.VisibleRows = max(1, (current.Bottom - current.Top - g_state.HeaderHeight - g_state.Padding) / g_state.CellHeight);
            current.Columns = max(1, (current.Right - current.Left - 2 * g_state.Padding) / g_state.CellWidth);
            if (current.ItemCount > static_cast<long long>(current.Columns) * current.VisibleRows)
                current.Columns = max(1, (current.Right - current.Left - 2 * g_state.Padding - 12) / g_state.CellWidth);
            current.ScrollRow = (std::clamp)(current.ScrollRow, 0, MaximumScrollRow(current));
            current.SlotLeft = current.Left + g_state.Padding + g_state.AnchorInset;
            current.SlotTop = current.Top + g_state.HeaderHeight + g_state.Padding / 2;
            PositionViewport(fence);
        }
        UpdateDesktopBackdrop();
        g_forceFrame = true;
        QueueFrame();
        ForgetArea(g_dragOriginal);
        ForgetArea(g_dragRect);
        if (g_previewRetiring)
        {
            // A covering layered preview can delay the ordinary paint dispatch. Finish the replacement now,
            // while the retained preview still covers it, rather than depending on a later uncovered WM_PAINT.
            PaintTransitionFrame();
        }
        g_dragFence = -1;
        LONGLONG notification = Ticks();
        SendPositionsSnapshot();
        Notify(EventKind::FenceRectChanged, fence, g_dragRect);
        g_profile.NotifyUs = Microseconds(Ticks() - notification);
        // A publication that arrived during the drag is read now, unless the move still has to reach Nax-Folders; then
        // RetryNotices reads it once Nax-Folders has the move.
        if (g_stateDeferred && g_notices.empty()) { g_stateDeferred = false; PostMessageW(g_list, g_stateMessage, g_token, 0); }
    }

    // The same rounding as Math.Round in Nax-Folders (halves to the even number), so both sides snap to the same line.
    int AlignNearest(int value, int origin, int cell)
    {
        return origin + static_cast<int>(std::nearbyint(static_cast<double>(value - origin) / cell)) * cell;
    }

    // Snaps a moved fence to Explorer's icon grid as Nax-Folders' FenceGrid.Snap does: the monitor under the middle of the
    // title bar (as WorkAreaPixels picks it), whole columns and rows, kept in that monitor's work area. Nax-Folders then
    // finds the fence already snapped and moves neither the fence nor its icons again.
    void SnapMove(RECT& rect)
    {
        if (!g_state.AlignToGrid) return;
        int cellWidth = g_state.CellWidth, cellHeight = g_state.CellHeight, padding = g_state.Padding;
        int offsetX = padding + g_state.AnchorInset, offsetY = g_state.HeaderHeight + padding / 2;
        RECT area = MonitorWorkArea(rect);
        // Exact monitor alignment takes precedence over the fence grid. Icon slots still use Explorer's grid.
        if (TouchesWorkEdge(rect, area)) return;
        int columns = max(1, static_cast<int>(std::nearbyint(static_cast<double>(rect.right - rect.left - 2 * padding) / cellWidth)));
        int rows = max(1, static_cast<int>(std::nearbyint(static_cast<double>(rect.bottom - rect.top - g_state.HeaderHeight - padding) / cellHeight)));
        columns = max(1, min(columns, static_cast<int>((area.right - area.left - 2 * padding) / cellWidth)));
        rows = max(1, min(rows, static_cast<int>((area.bottom - area.top - g_state.HeaderHeight - padding) / cellHeight)));
        int width = columns * cellWidth + 2 * padding, height = g_state.HeaderHeight + padding + rows * cellHeight;
        int left = AlignNearest(rect.left + offsetX, g_state.GridOriginX, cellWidth) - offsetX;
        int top = AlignNearest(rect.top + offsetY, g_state.GridOriginY, cellHeight) - offsetY;
        while (left < area.left) left += cellWidth;
        while (top < area.top) top += cellHeight;
        while (left + width > area.right && left - cellWidth >= area.left) left -= cellWidth;
        while (top + height > area.bottom && top - cellHeight >= area.top) top -= cellHeight;
        rect = { left, top, left + width, top + height };
    }

    void CaptureDragIcons(int fence)
    {
        g_dragIcons.reset();
        if (fence < 0 || fence >= g_state.Count || g_state.Fences[fence].RolledUp) return;
        int width = g_dragOriginal.right - g_dragOriginal.left, height = g_dragOriginal.bottom - g_dragOriginal.top;
        if (width <= 0 || height <= 0 || static_cast<long long>(width) * height > 16 * 1024 * 1024) return;
        try
        {
            auto surface = std::make_unique<ArgbSurface>(width, height);
            if (!surface->Valid()) return;
            surface->Clear();
            RECT body = BodyRect(g_state.Fences[fence]);
            if (PassThroughIconPaints())
            {
                ShellCall call;
                EnsureItemKeys();
                int saved = SaveDC(surface->Dc);
                SetViewportOrgEx(surface->Dc, -g_dragOriginal.left, -g_dragOriginal.top, nullptr);
                IntersectClipRect(surface->Dc, body.left, body.top, body.right, body.bottom);
                g_capturingDragIcons = true;
                struct ResetCapture { ~ResetCapture() { g_capturingDragIcons = false; } } reset;
                SendMessageW(g_list, WM_PRINTCLIENT, reinterpret_cast<WPARAM>(surface->Dc), PRF_CLIENT);
                RestoreDC(surface->Dc, saved);
                GdiFlush();
                bool anyRgb = false, anyAlpha = false;
                size_t count = static_cast<size_t>(width) * height;
                for (size_t i = 0; i < count; i++)
                {
                    DWORD p = surface->Pixels[i];
                    if (p & 0x00FFFFFF) anyRgb = true;
                    if (p >> 24) { anyAlpha = true; break; }
                }
                if (anyAlpha)
                {
                    for (size_t i = 0; i < count; i++)
                        if (!(surface->Pixels[i] >> 24)) surface->Pixels[i] = 0;
                }
                else if (anyRgb)
                {
                    for (size_t i = 0; i < count; i++)
                        if (surface->Pixels[i] & 0x00FFFFFF) surface->Pixels[i] |= 0xFF000000;
                }
            }
            else
            {
                g_icons.BlendIcons(surface->Dc, 255, &body, POINT{-g_dragOriginal.left, -g_dragOriginal.top},
                    [fence](int index) { return !g_state.OwnerCount || ItemOwner(index) == fence; });
            }
            g_dragIcons = std::move(surface);
        }
        catch (...) { g_dragIcons.reset(); }
    }

    void UpdateDrag(POINT point)
    {
        Measure measured{g_profile.Update};
        int dx = point.x - g_dragStart.x, dy = point.y - g_dragStart.y;
        RECT next = g_dragOriginal;
        if (g_drag == DragMode::Move)
        {
            OffsetRect(&next, dx, dy);
            UINT dpi = GetDpiForWindow(g_list);
            next = SnapEdges(next, MonitorWorkArea(next), MulDiv(16, dpi ? dpi : 96, 96));
        }
        else
        {
            if (g_dragEdges & EdgeLeft) next.left = min(next.left + dx, next.right - MinWidth);
            if (g_dragEdges & EdgeRight) next.right = max(next.right + dx, next.left + MinWidth);
            if (g_dragEdges & EdgeTop) next.top = min(next.top + dy, next.bottom - MinHeight);
            if (g_dragEdges & EdgeBottom) next.bottom = max(next.bottom + dy, next.top + MinHeight);
        }
        if (EqualRect(&next, &g_dragRect)) return;
        g_dragRect = next;
        if (!g_previewActive || g_previewPacer.Due(Ticks()))
        {
            KillTimer(g_list, PreviewTimer);
            g_previewTimerPending = false;
            if (!g_previewActive && !g_dragIcons && PassThroughIconPaints())
            {
                CaptureDragIcons(g_dragFence);
                if (!g_attached || g_drag == DragMode::None || g_dragFence < 0 || g_dragFence >= g_state.Count) return;
            }
            ShowGhost(next);
            g_previewPacer.Presented(Ticks());
            g_lastPreviewRect = next;
            g_lastPreviewValid = true;
            if (!g_previewActive && g_ghost && IsWindowVisible(g_ghost))
            {
                g_previewActive = true;
                UpdateDesktopBackdrop();
                if (!PassThroughIconPaints()) g_needsWakePaint = true;
                g_forceFrame = true;
                ForgetArea(g_dragOriginal);
                PaintTransitionFrame();
            }
        }
        else if (!g_previewTimerPending)
        {
            SetTimer(g_list, PreviewTimer, g_previewPacer.DelayMilliseconds(Ticks()), nullptr);
            g_previewTimerPending = true;
        }
    }

    void BeginDrag(DragMode mode, int fence, int edges, POINT point, bool capture = true)
    {
        g_profile = {};
        g_observedFrames = 0; g_iconUploads = 0; g_backgroundAtDragStart = g_backdrop.Updates;
        Measure measured{g_profile.Begin};
        bool needsFlush = g_needsWakePaint || g_framePosted || g_forceFrame || (!PassThroughIconPaints() && !g_itemLayoutReusable);
        if (!g_paintBatchDepth && needsFlush)
        {
            // A shell read/scroll can have a final paint queued when the next drag starts. Capture the current rows,
            // rather than declaring stale geometry reusable and putting the previous page into the drag preview.
            KillTimer(g_list, FlushFrameTimer); g_framePosted = false; g_forceFrame = true;
            InvalidateRect(g_list, nullptr, PassThroughIconPaints() ? TRUE : FALSE); UpdateWindow(g_list);
        }
        if (g_previewRetiring)
        {
            HideGhost(); g_previewRetiring = false;
            KillTimer(g_list, PreviewRetireTimer);
        }
        g_previewRetired = 0; g_previewRetireTimeouts = 0;
        g_previewRetireBlocked = 0; g_previewRetireAttempts = 0;
        g_drag = mode;
        g_dragFence = fence;
        g_dragEdges = edges;
        g_dragStart = point;
        g_dragOriginal = FullRect(g_state.Fences[fence]);
        g_dragRect = g_dragOriginal;
        g_previewActive = false;
        g_stateDeferred = false;
        g_previewTimerPending = false;
        g_lastPreviewValid = false;
        POINT screen = ToScreen(point);
        MONITORINFOEXW monitor = {}; monitor.cbSize = sizeof(monitor);
        DEVMODEW modeInfo = {}; modeInfo.dmSize = sizeof(modeInfo);
        int refresh = 60;
        if (GetMonitorInfoW(MonitorFromPoint(screen, MONITOR_DEFAULTTOPRIMARY), reinterpret_cast<MONITORINFO*>(&monitor)) && EnumDisplaySettingsW(monitor.szDevice, ENUM_CURRENT_SETTINGS, &modeInfo)) refresh = static_cast<int>(modeInfo.dmDisplayFrequency);
        g_previewPacer.Reset(Frequency(), refresh);
        g_dragIcons.reset();
        if (!PassThroughIconPaints()) CaptureDragIcons(fence);
        if (capture) SetCapture(g_list);
    }

    LPCWSTR CursorFor(int edges)
    {
        if ((edges & (EdgeRight | EdgeBottom)) == (EdgeRight | EdgeBottom) || (edges & (EdgeLeft | EdgeTop)) == (EdgeLeft | EdgeTop)) return IDC_SIZENWSE;
        if ((edges & (EdgeLeft | EdgeBottom)) == (EdgeLeft | EdgeBottom) || (edges & (EdgeRight | EdgeTop)) == (EdgeRight | EdgeTop)) return IDC_SIZENESW;
        if (edges & (EdgeLeft | EdgeRight)) return IDC_SIZEWE;
        return IDC_SIZENS;
    }

    void ReportRectangle(POINT end)
    {
        RECT band = { min(g_bandStart.x, end.x), min(g_bandStart.y, end.y), max(g_bandStart.x, end.x), max(g_bandStart.y, end.y) };
        if (band.right - band.left >= MinWidth && band.bottom - band.top >= MinHeight) SendEvent(EventKind::RectangleDrawn, -1, band, ToScreen(end));
    }

    bool StartPaintBatch(bool positions)
    {
        if (g_paintBatchDepth >= 8) return false;
        if (!g_paintBatchDepth)
        {
            if (!(GetWindowLongPtrW(g_list, GWL_STYLE) & WS_VISIBLE)) return false;
            g_batchMoves = false;
        }
        g_batchMoves |= positions;
        if (positions) g_itemLayoutReusable = false;
        g_paintBatchDepth++; g_profile.Batches++;
        SetTimer(g_list, PaintBatchTimer, 300, nullptr);
        return true;
    }

    void FinishPaintBatch()
    {
        bool active = g_paintBatchDepth > 0;
        g_paintBatchDepth = 0;
        KillTimer(g_list, PaintBatchTimer);
        if (active)
        {
            if (g_batchMoves || g_paintDeferred) QueueFrame();
        }
        g_batchMoves = false;
        g_paintDeferred = false;
    }

    void EndPaintBatch()
    {
        if (g_paintBatchDepth == 1) FinishPaintBatch();
        else if (g_paintBatchDepth > 1) g_paintBatchDepth--;
    }

    LRESULT CALLBACK ListProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        UINT previousMessage = g_currentListMessage; g_currentListMessage = message;
        unsigned long long previousPaint = g_currentPaintSerial;
        if (message == WM_PAINT) g_currentPaintSerial = ++g_paintSerial;
        struct RestoreMessage { UINT Previous; unsigned long long Paint; ~RestoreMessage() { g_currentListMessage = Previous; g_currentPaintSerial = Paint; } } restore{previousMessage, previousPaint};
        static const UINT queryPaint = RegisterWindowMessageW(QueryPaintMessage);
        static const UINT diagnosticDrag = RegisterWindowMessageW(DiagnosticDragMessage);
        static const UINT paintBatch = RegisterWindowMessageW(PaintBatchMessage);
        static const UINT snapshot = RegisterWindowMessageW(SnapshotMessage);
        if (message == RevealItemMessage()) { if (wParam == g_token) RevealItem(static_cast<unsigned long long>(lParam)); return 0; }
        if (message == RevealItemIndexMessage())
        {
            if (wParam != g_token) return 0;
            EnsureItemKeys();
            int index = static_cast<int>(lParam);
            auto key = g_itemKeys.find(index);
            if (key != g_itemKeys.end()) RevealItem(key->second);
            else if (!(GetWindowLongPtrW(g_list, GWL_STYLE) & LVS_OWNERDATA))
                RevealItem(static_cast<unsigned int>(SendMessageW(g_list, LVM_MAPINDEXTOID, index, 0)));
            return 0;
        }
        if (message == FlushFrameMessage())
        {
            if (wParam != g_token) return 0;
            if (!g_framePosted) return 1;
            g_framePosted = false; KillTimer(hwnd, FlushFrameTimer); g_forceFrame = true;
            if (PassThroughIconPaints() && AnyHiding()) EnsureItemKeys(true);
            InvalidateRect(hwnd, nullptr, PassThroughIconPaints() ? TRUE : FALSE);
            if (g_previewRetiring) PaintTransitionFrame();
            return 1;
        }
        if (message == snapshot) return wParam == g_token && SendPositionsSnapshot(static_cast<int>(lParam)) ? 1 : 0;
        if (message == paintBatch)
        {
            if (wParam != g_token) return -1;
            if (!g_layered) return -2;
            if (lParam == 1 || lParam == 2)
            {
                if (!StartPaintBatch(lParam == 2)) return -4;
            }
            else if (lParam == 0)
            {
                EndPaintBatch();
            }
            else return 0;
            return 1;
        }
        // An isolated diagnostic supplies coordinates directly. Real or visibility-generated mouse messages must not
        // replace those coordinates or accidentally activate desktop icons while the test is moving them.
        if (g_state.DiagnosticMode && ((message >= WM_MOUSEFIRST && message <= WM_MOUSELAST) || message == WM_CONTEXTMENU)) return 0;
        if (message == WM_PAINT && (g_paintBatchDepth || g_framePosted))
        {
            // Folder-view COM calls can synchronously pump a full paint for each queried icon. Keep the last composed
            // frame on screen until the short read/move transaction ends, then invalidate once. The timer is a fail-safe.
            ValidateRect(hwnd, nullptr);
            g_profile.SuppressedPaints++;
            g_paintDeferred = true;
            return 0;
        }
        if (message == WM_PAINT && g_layered && !ObserveIconPaints() && !PassThroughIconPaints() && !g_forceFrame && !g_needsWakePaint && g_lastFrame && Ticks() - g_lastFrame < Frequency() / 60)
        {
            // Explorer can queue a repaint for each desktop item. Preserve the last composed frame while those requests
            // drain, then paint the final state once. Measuring from frame completion also bounds expensive GDI frames.
            ValidateRect(hwnd, nullptr);
            if (!g_framePending)
            {
                g_framePending = true;
                int delay = max(1, static_cast<int>((Frequency() / 60 - (Ticks() - g_lastFrame)) * 1000 / Frequency()) + 1);
                SetTimer(hwnd, FrameTimer, delay, nullptr);
            }
            return 0;
        }
        if (message == diagnosticDrag)
        {
            // This API exists only for an explicitly opted-in, isolated diagnostic controller. It never injects input.
            if (!g_state.DiagnosticMode || (wParam & ~WPARAM{0xFFFF}) != (g_token & ~WPARAM{0xFFFF})) return 0;
            int operation = static_cast<int>(wParam & 255), fence = static_cast<int>((wParam >> 8) & 255);
            POINT point = { static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)) };
            if (operation == 1)
            {
                if (g_drag != DragMode::None || fence < 0 || fence >= g_state.Count) return 0;
                BeginDrag(DragMode::Move, fence, 0, point, false);
            }
            else if (operation == 2) { if (g_drag == DragMode::None) return 0; UpdateDrag(point); }
            else if (operation == 3) EndDrag(true);
            else if (operation == 4) EndDrag(false);
            else if (operation == 7) return ScrollFence(fence, point.x) ? 1 : 0;
            else if (operation == 8) return WheelScroll(point, -WHEEL_DELTA) ? 1 : 0;
            else if (operation == 9)
            {
                if (g_drag != DragMode::None || fence < 0 || fence >= g_state.Count) return 0;
                BeginDrag(DragMode::Resize, fence, EdgeRight | EdgeBottom, point, false);
            }
            else if (operation == 10) return RequestFenceMenu(point) ? 1 : 0;
            else if (operation == 6) { /* A diagnostic ping returns before Explorer's default message handling. */ }
            else if (operation == 5)
            {
                ULONG_PTR ghost = reinterpret_cast<ULONG_PTR>(g_ghost);
                RECT windowRect = {}; GetWindowRect(g_ghost, &windowRect);
                std::vector<POINT> metrics = {{g_profile.Begin.MaxUs, g_profile.Update.Count},
                    {g_profile.Update.MaxUs, g_profile.Update.TotalUs}, {g_profile.Preview.Count, g_profile.Preview.MaxUs},
                    {g_profile.Paint.Count, g_profile.Paint.MaxUs}, {g_profile.Identities, g_profile.Commit.MaxUs},
                    {g_profile.MaxPreviewGapUs, g_icons.LastFailure}, {g_profile.EnumerateUs, g_profile.PositionUs}, {g_profile.MovedItems, g_profile.NotifyUs},
                    {g_previewError, windowRect.right - windowRect.left}, {windowRect.bottom - windowRect.top, IsIconic(g_ghost)},
                    {g_profile.Batches, g_profile.SuppressedPaints}, {0, static_cast<LONG>(g_stateMessage)},
                    {g_profile.Replay.Count, g_profile.Replay.TotalUs}, {g_profile.Replay.MaxUs, g_profile.DirectReplays},
                    {g_profile.NestedPaints, g_profile.MaxDrawDepth}, {g_observedFrames, g_iconUploads},
                    {g_backdrop.Updates - g_backgroundAtDragStart, g_backdrop.Error},
                    {g_previewRetired, g_previewRetireTimeouts}, {g_previewRetireBlocked, g_previewRetireAttempts}};
                SendEvent(EventKind::DragProfile, g_dragFence, g_dragRect, POINT{static_cast<LONG>(ghost), static_cast<LONG>(ghost >> 32)}, metrics);
            }
            else return 0;
            return 1;
        }
        if (message == queryPaint)
        {
            if (wParam != g_token) return 0;
            RECT counts = { g_beginFrames, g_endFrames, g_bufferedFrames, g_lastDrawResult };
            SendEvent(EventKind::PaintStatus, (g_layered ? 1 : 0) | (g_state.Count << 1), counts, POINT{g_icons.LastFailure, g_identityFailure});
            return 1;
        }
        if (message == g_stateMessage)
        {
            if (wParam != g_token) return 0;
            if (g_committing || g_shellCallDepth || g_scrollFence >= 0 || g_renderBusy)
            {
                SetTimer(hwnd, StateRetryTimer, 50, nullptr);
                return 1;
            }
            // A publication made before Nax-Folders has a pending fence move or scroll would put the fence back.
            if (g_drag != DragMode::None || !g_notices.empty()) { g_stateDeferred = true; return 1; }
            auto previousStamp = PresentationStamp(g_state);
            std::vector<RECT> previousAreas;
            for (int i = 0; i < g_state.Count; i++) previousAreas.push_back(FullRect(g_state.Fences[i]));
            bool wasHidingAll = g_state.HiddenAll != 0;
            bool wasAnyHiding = AnyHiding();
            int oldOpacity = g_state.PresentationOpacity;
            SharedFence hovered = g_hoverFence >= 0 ? g_state.Fences[g_hoverFence] : SharedFence{};
            int previousHover = g_hoverFence;
            if (!ReadState() || previousStamp == PresentationStamp(g_state)) return 1;
            if (previousHover >= 0 && (previousHover >= g_state.Count || !g_state.Fences[previousHover].ExpandOnHover ||
                !g_state.Fences[previousHover].RolledUp || !IsShown(g_state.Fences[previousHover]) ||
                memcmp(&hovered, &g_state.Fences[previousHover], sizeof(SharedFence)) != 0)) SetHoverFence(-1);
            bool nowAnyHiding = AnyHiding();
            UpdateDesktopBackdrop();
            if (g_backdrop.Ready() && g_backdrop.BehindView())
            {
                if (oldOpacity < 255 && g_state.PresentationOpacity == 255)
                {
                    ResetDirtySurfaceForNativePassThrough(true);
                }
                else if (g_state.PresentationOpacity < 255)
                {
                    g_needsWakePaint = true;
                    g_forceFrame = true;
                    if (oldOpacity == 255)
                    {
                        int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
                        if (count > 0) SendMessageW(g_list, LVM_REDRAWITEMS, 0, count - 1);
                    }
                    QueueFrame();
                    RedrawAllItems();
                }
                else if (wasAnyHiding || nowAnyHiding || wasHidingAll != (g_state.HiddenAll != 0))
                {
                    if (nowAnyHiding) EnsureItemKeys();
                    for (const auto& area : previousAreas) ForgetArea(area);
                    ForgetAllFences();
                    if (wasHidingAll != (g_state.HiddenAll != 0)) RedrawAllItems();
                }
                return 1;
            }
            for (const auto& area : previousAreas) ForgetArea(area);
            g_needsWakePaint = true;
            g_forceFrame = true;
            QueueFrame();
            ForgetAllFences();
            // Hiding all icons or showing them again touches icons anywhere on the desktop.
            if (wasHidingAll != (g_state.HiddenAll != 0) || oldOpacity != g_state.PresentationOpacity) RedrawAllItems();
            return 1;
        }
        if (message == g_detachMessage)
        {
            if (wParam != g_token) return 0;
            // Inside a shell call or a paint that pumps messages, detaching now would release the folder view or free the
            // icon surface under the caller. The detach then runs from a timer once those calls have returned.
            if (DetachMustWait())
            {
                g_detachPending = true;
                SetTimer(hwnd, DetachTimer, 50, nullptr);
                return 1;
            }
            Detach();
            return 1;
        }
        POINT point = { static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)) };
        if (g_state.PresentationOpacity < 255 && (message == WM_MOUSEMOVE || message == WM_MOUSEWHEEL || message == WM_KEYDOWN || message == WM_LBUTTONDOWN || message == WM_RBUTTONDOWN))
        {
            g_state.PresentationOpacity = 255;
            UpdateDesktopBackdrop();
            if (g_backdrop.Ready() && g_backdrop.BehindView())
            {
                ResetDirtySurfaceForNativePassThrough(true);
            }
            else
            {
                g_needsWakePaint = true;
                RedrawAllItems(); ForgetAllFences();
            }
            SendEvent(EventKind::DesktopActivity);
        }
        switch (message)
        {
        case WM_SETCURSOR:
        {
            POINT cursor;
            GetCursorPos(&cursor);
            ScreenToClient(hwnd, &cursor);
            if (g_scrollFence >= 0 || ScrollbarAt(cursor) >= 0) { SetCursor(LoadCursorW(nullptr, IDC_ARROW)); return TRUE; }
            int fence = -1;
            int edges = EdgesAt(cursor, &fence);
            if (edges)
            {
                SetCursor(LoadCursorW(nullptr, CursorFor(edges)));
                return TRUE;
            }
            if (HeaderAt(cursor) >= 0)
            {
                SetCursor(LoadCursorW(nullptr, IDC_SIZEALL));
                return TRUE;
            }
            break;
        }
        case WM_LBUTTONDOWN:
        {
            if (int scroll = ScrollbarAt(point); scroll >= 0)
            {
                RECT thumb = ScrollThumb(g_state.Fences[scroll], g_state.HeaderHeight);
                if (PtInRect(&thumb, point))
                {
                    g_scrollFence = scroll; g_scrollGrab = point.y - thumb.top; SetCapture(hwnd);
                }
                else ScrollFence(scroll, g_state.Fences[scroll].ScrollRow + (point.y < thumb.top ? -1 : 1) * g_state.Fences[scroll].VisibleRows);
                return 0;
            }
            int fence = -1;
            if (int edges = EdgesAt(point, &fence))
            {
                BeginDrag(DragMode::Resize, fence, edges, point);
                return 0;
            }
            fence = HeaderAt(point);
            if (fence >= 0)
            {
                BeginDrag(DragMode::Move, fence, 0, point);
                return 0;
            }
            bool inRolledBody = false;
            FenceAt(point, &inRolledBody);
            if (inRolledBody && !ItemAt(point)) break;
            if (!ItemAt(point))
            {
                // Explorer draws its selection rectangle inside this call and returns when the button is released.
                g_bandStart = point;
                g_bandPossible = true;
                LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
                if (g_bandPossible && !(GetKeyState(VK_LBUTTON) & 0x8000))
                {
                    g_bandPossible = false;
                    POINT end;
                    GetCursorPos(&end);
                    ScreenToClient(hwnd, &end);
                    ReportRectangle(end);
                }
                return result;
            }
            break;
        }
        case WM_MOUSEMOVE:
            if (g_scrollFence >= 0 && g_scrollFence < g_state.Count)
            {
                ScrollFence(g_scrollFence, ScrollRowAt(g_state.Fences[g_scrollFence], g_state.HeaderHeight, point.y, g_scrollGrab));
                return 0;
            }
            if (g_drag != DragMode::None)
            {
                UpdateDrag(point);
                return 0;
            }
            UpdateHover(point);
            break;
        case WM_LBUTTONUP:
            if (g_scrollFence >= 0)
            {
                g_scrollFence = -1;
                if (GetCapture() == hwnd) ReleaseCapture();
                return 0;
            }
            if (g_drag != DragMode::None)
            {
                EndDrag(true);
                return 0;
            }
            if (g_bandPossible)
            {
                g_bandPossible = false;
                ReportRectangle(point);
            }
            break;
        case WM_CAPTURECHANGED:
            g_scrollFence = -1;
            if (g_drag != DragMode::None && reinterpret_cast<HWND>(lParam) != hwnd) EndDrag(false);
            break;
        case WM_MOUSEWHEEL:
        {
            POINT client = point; ScreenToClient(hwnd, &client);
            if (!(GET_KEYSTATE_WPARAM(wParam) & MK_CONTROL) && WheelScroll(client, GET_WHEEL_DELTA_WPARAM(wParam))) return 0;
            break;
        }
        case WM_LBUTTONDBLCLK:
        {
            int fence = HeaderAt(point);
            if (fence >= 0)
            {
                SendEvent(EventKind::HeaderDoubleClick, fence, FullRect(g_state.Fences[fence]), ToScreen(point));
                return 0;
            }
            if (!ItemAt(point))
            {
                bool inRolledBody = false;
                if (FenceAt(point, &inRolledBody) < 0 && !SendEvent(EventKind::DesktopDoubleClick, -1, RECT{}, ToScreen(point)) && g_state.HiddenAll)
                {
                    // Nax-Folders does not respond, but the user must always be able to bring hidden icons back. A later
                    // publication from Nax-Folders decides again.
                    g_state.HiddenAll = 0;
                    UpdateDesktopBackdrop();
                    if (!PassThroughIconPaints())
                    {
                        g_forceFrame = true;
                        QueueFrame();
                    }
                    ForgetAllFences();
                    RedrawAllItems();
                }
            }
            break;
        }
        case WM_RBUTTONDOWN:
            if (ContextFenceAt(point) >= 0) return 0;
            break;
        case WM_RBUTTONUP:
        {
            if (RequestFenceMenu(point)) return 0;
            break;
        }
        case WM_CONTEXTMENU:
        {
            POINT client = { static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)) };
            ScreenToClient(hwnd, &client);
            if (lParam != -1 && RequestFenceMenu(client)) return 0;
            break;
        }
        case WM_SETREDRAW:
        {
            // Explorer suppresses redraw during Refresh, then can resume internally without sending WM_SETREDRAW(TRUE).
            // Its moves bypass LVM_SETITEMPOSITION. Debounce recovery from either edge of the external transaction;
            // our own guarded shell reads and paints must not invalidate themselves or schedule another reading.
            bool refreshed = !g_renderBusy && !g_shellCallDepth && !g_paintBatchDepth;
            if (refreshed) { g_itemLayoutReusable = false; g_itemKeys.clear(); }
            LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
            if (refreshed)
            {
                SetTimer(hwnd, PositionsTimer, 300, nullptr);
                QueueFrame();
            }
            return result;
        }
        case LVM_SETITEMPOSITION:
        case LVM_SETITEMPOSITION32:
        {
            g_itemLayoutReusable = false;
            LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
            SetTimer(hwnd, PositionsTimer, 300, nullptr);
            QueueFrame();
            return result;
        }
        case WM_TIMER:
            if (wParam == PreviewRetireTimer)
            {
                KillTimer(hwnd, PreviewRetireTimer);
                if (g_previewRetiring)
                {
                    // Allocation or paint failure must never leave a stale preview above the desktop.
                    g_previewRetireTimeouts++;
                    HideGhost(); g_previewRetiring = false; g_dragIcons.reset();
                    g_needsWakePaint = true; QueueFrame();
                }
                return 0;
            }
            if (wParam == FlushFrameTimer)
            {
                KillTimer(hwnd, FlushFrameTimer); g_framePosted = false; g_forceFrame = true;
                InvalidateRect(hwnd, nullptr, PassThroughIconPaints() ? TRUE : FALSE);
                if (g_previewRetiring) PaintTransitionFrame();
                return 0;
            }
            if (wParam == FrameTimer)
            {
                KillTimer(hwnd, FrameTimer); g_framePending = false; g_forceFrame = true;
                InvalidateRect(hwnd, nullptr, PassThroughIconPaints() ? TRUE : FALSE); return 0;
            }
            if (wParam == PaintBatchTimer) { FinishPaintBatch(); return 0; }
            if (wParam == PreviewTimer)
            {
                KillTimer(hwnd, PreviewTimer);
                g_previewTimerPending = false;
                if (g_drag != DragMode::None && (!g_lastPreviewValid || !EqualRect(&g_dragRect, &g_lastPreviewRect)))
                {
                    ShowGhost(g_dragRect); g_previewPacer.Presented(Ticks()); g_lastPreviewRect = g_dragRect; g_lastPreviewValid = true;
                }
                return 0;
            }
            if (wParam == HoverTimer)
            {
                if (!g_iconDragging && g_drag == DragMode::None)
                {
                    POINT cursor = {};
                    GetCursorPos(&cursor);
                    HWND underCursor = WindowFromPoint(cursor);
                    if (underCursor != g_list && !IsChild(g_list, underCursor)) SetHoverFence(-1);
                    else { ScreenToClient(hwnd, &cursor); UpdateHover(cursor); }
                }
                return 0;
            }
            if (wParam == PositionsTimer)
            {
                KillTimer(hwnd, PositionsTimer);
                SendEvent(EventKind::PositionsChanged);
                return 0;
            }
            if (wParam == NoticeTimer) { RetryNotices(); return 0; }
            if (wParam == DetachTimer)
            {
                if (!DetachMustWait())
                {
                    KillTimer(hwnd, DetachTimer);
                    bool pending = g_detachPending;
                    g_detachPending = false;
                    if (pending) Detach();
                }
                return 0;
            }
            if (wParam == ControllerTimer)
            {
                // Used only when the wait for the controller's end could not be registered.
                if (g_controllerProcess && WaitForSingleObject(g_controllerProcess, 0) == WAIT_OBJECT_0) PostMessageW(hwnd, g_detachMessage, g_token, 0);
                return 0;
            }
            if (wParam == StateRetryTimer)
            {
                KillTimer(hwnd, StateRetryTimer);
                PostMessageW(hwnd, g_stateMessage, g_token, 0);
                return 0;
            }

            break;
        case WM_NCDESTROY:
            // The desktop list goes away while Explorer keeps running. Nax-Folders did not ask for this, so it may attach
            // the module again to the new list.
            Detach();
            break;
        }
        bool invalidatedItems = message == LVM_SETITEMCOUNT || message == LVM_INSERTITEMW || message == LVM_INSERTITEMA || message == LVM_DELETEITEM ||
            message == LVM_DELETEALLITEMS || message == LVM_SORTITEMS || message == LVM_SORTITEMSEX ||
            message == LVM_ARRANGE || message == LVM_SETICONSPACING || message == LVM_SETVIEW || message == LVM_SETIMAGELIST ||
            message == LVM_SETITEMA || message == LVM_SETITEMW || message == LVM_SETITEMTEXTA || message == LVM_SETITEMTEXTW ||
            message == WM_SIZE || message == WM_SETFONT || message == WM_THEMECHANGED || message == WM_DPICHANGED || message == WM_STYLECHANGED;
        if (invalidatedItems) { g_itemLayoutReusable = false; g_itemKeys.clear(); }
        LRESULT result = DefSubclassProc(hwnd, message, wParam, lParam);
        if (invalidatedItems && PassThroughIconPaints() && AnyHiding() && g_state.OwnerCount > 0 && !g_renderBusy && !g_shellCallDepth && !g_paintBatchDepth && !g_drawDepth)
            QueueFrame();
        if ((message == WM_SIZE || message == WM_DPICHANGED || message == WM_DISPLAYCHANGE) && g_attached && g_layered && !g_renderBusy &&
            (g_backdrop.BehindView() || DesktopBackdrop::CanSitBehindView(g_defView)))
        {
            g_backdrop.ResetDeviceRetryCooldown();
            UpdateDesktopBackdrop();
        }
        return result;
    }

    void Detach()
    {
        if (!g_attached) return;
        g_detachPending = false;
        bool wasBehind = g_backdrop.Ready() && g_backdrop.BehindView();
        bool wasHidingAll = g_state.HiddenAll != 0;
        bool wasAnyHiding = AnyHiding();
        bool wasFaded = g_state.PresentationOpacity < 255;
        bool wasDirty = g_surfaceDirty;
        KillTimer(g_list, DetachTimer);
        KillTimer(g_list, NoticeTimer); g_notices.clear(); g_stateDeferred = false;
        KillTimer(g_list, ControllerTimer);
        KillTimer(g_list, StateRetryTimer);
        FinishPaintBatch();
        KillTimer(g_list, FrameTimer); g_framePending = false; g_lastFrame = 0; g_forceFrame = true;
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
        if (g_drag != DragMode::None) EndDrag(false);
        g_scrollFence = -1; g_wheelFence = -1; g_wheelRemainder = 0;
        if (GetCapture() == g_list) ReleaseCapture();
        bool unparked = false;
        try { unparked = RestoreParkedIcons(); } catch (...) { g_icons.LastFailure = 9; }
        bool hadPendingFrame = g_framePosted || g_paintDeferred;
        DestroyGhost();
        g_buffering = false;
        g_replaying = false;
        g_capturing = false;
        g_passthrough = false;
        g_capturingDragIcons = false;
        g_ensuringItemKeys = false;
        g_drawDepth = 0;
        KillTimer(g_list, PositionsTimer);
        KillTimer(g_list, HoverTimer);
        g_hoverFence = -1;
        g_iconDragging = false;
        g_surfaceDirty = false;
        // Render a plain icon frame before handing the windows back, restoring any hidden icons as well.
        g_clearOnly = true;
        if (!wasBehind) ForgetAllFences();
        g_state.Count = 0;
        g_state.HiddenAll = 0;
        g_state.PresentationOpacity = 255;
        g_backdrop.Reset();
        // Unparking starts another short paint batch. Its posted completion must not suppress this final plain frame.
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
        KillTimer(g_list, FrameTimer); g_framePending = false; g_forceFrame = true; g_itemLayoutReusable = false;
        if (wasBehind)
        {
            g_clearOnly = false;
            RemoveWindowSubclass(g_defView, DefViewProc, SubclassId);
            RemoveWindowSubclass(g_list, ListProc, SubclassId);
            if (wasHidingAll || wasAnyHiding || wasFaded || wasDirty || unparked || hadPendingFrame)
            {
                int count = static_cast<int>(SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0));
                if (count > 0) SendMessageW(g_list, LVM_REDRAWITEMS, 0, count - 1);
                RedrawWindow(g_defView, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
            }
        }
        else
        {
            InvalidateRect(g_list, nullptr, FALSE);
            if (wasHidingAll) RedrawAllItems();
            UpdateWindow(g_list);
            g_clearOnly = false;
            RemoveWindowSubclass(g_defView, DefViewProc, SubclassId);
            RemoveWindowSubclass(g_list, ListProc, SubclassId);
        }
        g_attached = false;
        g_icons.Reset();
        if (g_font) DeleteObject(g_font);
        g_font = nullptr;
        g_itemKeys.clear();
        if (g_folderView) g_folderView->Release();
        g_folderView = nullptr;
        // The callback only posts a message, so waiting here cannot reenter the list thread.
        if (g_controllerWait) UnregisterWaitEx(g_controllerWait, INVALID_HANDLE_VALUE);
        g_controllerWait = nullptr;
        if (g_controllerProcess) CloseHandle(g_controllerProcess);
        g_controllerProcess = nullptr;
        g_detached = true;
        SendEvent(EventKind::Detached);
        if (g_publication) UnmapViewOfFile(g_publication);
        g_publication = nullptr;
        g_controllerWindow = nullptr;
        g_controllerPid = 0;
        g_token = 0;
    }

    template<typename Work>
    void WithAttachmentGuard(Work work)
    {
        if (g_attached || g_attaching) return;
        g_attaching = true;
        struct ResetAttempt { ~ResetAttempt() { g_attaching = false; } } reset;
        work();
    }

    struct AttachmentReply
    {
        HANDLE Mapping;
        HWND Window;
        WPARAM Token;
    };
    static_assert(sizeof(AttachmentReply) == 24);

    HANDLE OpenController(DWORD& pid, AttachmentReply& reply)
    {
        // The hook's own loaded image determines the channel. No window message supplies a pipe name.
        std::wstring file(MAX_PATH, L'\0');
        DWORD length = 0;
        for (;;)
        {
            length = GetModuleFileNameW(g_instance, file.data(), static_cast<DWORD>(file.size()));
            if (length < file.size()) break;
            if (file.size() >= 32768) return nullptr;
            file.resize((std::min)(file.size() * 2, size_t{32768}));
        }
        if (length < 45 || wcscmp(file.data() + length - 4, L".dll")) return nullptr;
        const wchar_t* channel = file.data() + length - 44;
        if (channel[-1] != L'-' || wcsspn(channel, L"0123456789abcdefABCDEF") != 40) return nullptr;
        wchar_t controller[9] = {};
        wmemcpy(controller, channel, 8);
        pid = wcstoul(controller, nullptr, 16);
        if (!pid) return nullptr;
        std::wstring name = L"\\\\.\\pipe\\Naxterra.NaxFolders.Shell.Attach.";
        name.append(channel, 40);
        HANDLE pipe = CreateFileW(name.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) return nullptr;
        ULONG server = 0;
        OVERLAPPED operation = {};
        operation.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        bool complete = false;
        HANDLE process = nullptr;
        if (operation.hEvent && GetNamedPipeServerProcessId(pipe, &server) && server == pid)
            process = OpenProcess(SYNCHRONIZE | PROCESS_DUP_HANDLE, FALSE, pid);
        if (process)
        {
            DWORD read = 0;
            if (ReadFile(pipe, &reply, sizeof(reply), &read, &operation))
                complete = read == sizeof(reply);
            else if (GetLastError() == ERROR_IO_PENDING)
            {
                if (WaitForSingleObject(operation.hEvent, 200) != WAIT_OBJECT_0)
                    CancelIoEx(pipe, &operation);
                complete = GetOverlappedResult(pipe, &operation, &read, TRUE) && read == sizeof(reply);
            }
        }
        if (operation.hEvent) CloseHandle(operation.hEvent);
        CloseHandle(pipe);
        if (complete) return process;
        if (process) CloseHandle(process);
        return nullptr;
    }

    void Attach(HWND requestedList)
    {
        // Obtaining IFolderView can pump Explorer's message queue and re-enter the hook before attachment completes.
        WithAttachmentGuard([requestedList]
        {
            HWND progman = FindWindowW(L"Progman", nullptr);
            HWND defView = FindWindowExW(progman, nullptr, L"SHELLDLL_DefView", nullptr);
            HWND worker = nullptr;
            while (!defView && (worker = FindWindowExW(nullptr, worker, L"WorkerW", nullptr)) != nullptr)
            {
                defView = FindWindowExW(worker, nullptr, L"SHELLDLL_DefView", nullptr);
            }
            HWND list = defView ? FindWindowExW(defView, nullptr, L"SysListView32", L"FolderView") : nullptr;
            if (!list || list != requestedList || GetWindowThreadProcessId(list, nullptr) != GetCurrentThreadId()) return;
            AttachmentReply reply = {};
            DWORD pid = 0;
            g_controllerProcess = OpenController(pid, reply);
            if (!g_controllerProcess) return;
            struct ReleaseFailedAttachment
            {
                ~ReleaseFailedAttachment()
                {
                    if (g_attached) return;
                    if (g_publication) UnmapViewOfFile(g_publication);
                    if (g_controllerProcess) CloseHandle(g_controllerProcess);
                    g_publication = nullptr;
                    g_controllerProcess = nullptr;
                    g_controllerWindow = nullptr;
                    g_controllerPid = 0;
                    g_token = 0;
                }
            } cleanup;
            HANDLE mapping = nullptr;
            if (!reply.Mapping || reply.Mapping == INVALID_HANDLE_VALUE ||
                !DuplicateHandle(g_controllerProcess, reply.Mapping, GetCurrentProcess(), &mapping, FILE_MAP_READ, FALSE, 0)) return;
            g_publication = static_cast<const SharedState*>(MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, sizeof(SharedState)));
            CloseHandle(mapping);
            g_controllerPid = pid;
            g_controllerWindow = reply.Window;
            g_token = reply.Token;
            if (!(g_token >> 16) || !Controller() || !ReadState()) return;
            g_list = list;
            g_defView = defView;
            g_layered = (GetWindowLongPtrW(defView, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;
            g_folderView = OpenDesktopFolderView();
            // Sweep any orphaned backdrop windows from prior sessions before installing subclasses.
            DesktopBackdrop::DestroyStaleWindows(g_defView);
            if (!SetWindowSubclass(g_defView, DefViewProc, SubclassId, 0))
            {
                if (g_folderView) g_folderView->Release();
                g_folderView = nullptr;
                return;
            }
            if (!SetWindowSubclass(g_list, ListProc, SubclassId, 0))
            {
                RemoveWindowSubclass(g_defView, DefViewProc, SubclassId);
                if (g_folderView) g_folderView->Release();
                g_folderView = nullptr;
                return;
            }
            // Stay loaded after Nax-Folders removes its hook, so a subclass procedure never points into unloaded code. The
            // module is pinned only once its subclasses are in place; a failed attempt leaves nothing behind in Explorer.
            HMODULE self = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, reinterpret_cast<LPCWSTR>(&Attach), &self);
            // A previous attachment's timers and frame state never carry over.
            g_detached = false; g_detachPending = false;
            g_framePosted = false; g_framePending = false; g_stateDeferred = false; g_notices.clear();
            g_watch = { g_list, g_token };
            if (!RegisterWaitForSingleObject(&g_controllerWait, g_controllerProcess, ControllerEnded, &g_watch, INFINITE, WT_EXECUTEONLYONCE))
            {
                // Without the wait, a timer checks whether Nax-Folders still runs.
                g_controllerWait = nullptr;
                SetTimer(g_list, ControllerTimer, 2000, nullptr);
            }
            g_attached = true;
            g_surfaceDirty = false;
            g_passthrough = false;
            g_capturingDragIcons = false;
            g_ensuringItemKeys = false;
            UpdateDesktopBackdrop();
            bool needsInitialIconPaint = !g_backdrop.Ready() || !g_backdrop.BehindView() || AnyHiding() || g_state.PresentationOpacity < 255;
            g_needsWakePaint = needsInitialIconPaint && (!g_backdrop.Ready() || !g_backdrop.BehindView() || g_state.PresentationOpacity < 255);

            g_instanceId = (GetTickCount() ^ (GetCurrentProcessId() << 16)) | 1;
            g_dragSequence = 0;
            if (needsInitialIconPaint)
            {
                if (AnyHiding()) EnsureItemKeys();
                ForgetAllFences();
                if (g_state.HiddenAll || g_state.PresentationOpacity < 255) RedrawAllItems();
            }
            RECT instance = { 0, static_cast<LONG>(g_instanceId), 0, 0 };
            if (!SendEvent(EventKind::Attached, -1, instance, POINT{})) Detach();
        });
    }
}

extern "C" __declspec(dllexport) LRESULT CALLBACK NaxFoldersHookProc(int code, WPARAM wParam, LPARAM lParam)
{
    if (code >= 0 && wParam == PM_REMOVE && lParam && !g_attached)
    {
        static const UINT attach = RegisterWindowMessageW(AttachMessage);
        const auto& message = *reinterpret_cast<const MSG*>(lParam);
        if (message.message == attach) Attach(message.hwnd);
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID reserved)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        DisableThreadLibraryCalls(module);
        g_instance = module;
        g_stateMessage = RegisterWindowMessageW(StateChangedMessage);
        g_detachMessage = RegisterWindowMessageW(DetachMessage);
        g_dragMessage = RegisterWindowMessageW(DragMessage);
    }
    else if (reason == DLL_PROCESS_DETACH && reserved != nullptr)
    {
        // During process termination, abandon COM and HWND handles without running DirectComposition
        // Commit, COM Release, or DestroyWindow under the OS loader lock.
        g_backdrop.Abandon();
    }
    return TRUE;
}
