// Tests the actual native paint pipeline without attaching to Explorer or reading desktop data.
#include "../../src/NaxFolders.Shell/NaxFolders.Shell.cpp"
#include <cstdio>
#include <stdexcept>
#include <algorithm>

namespace
{
    void Require(bool condition, const char* message) { if (!condition) throw std::runtime_error(message); }
    constexpr DWORD Marker = 0xFF2468AC;
    struct Surface
    {
        ArgbSurface Image{600, 300};
        Surface() { Require(Image.Valid(), "DIB allocation failed"); Image.Clear(); }
        void Mark(RECT rect)
        {
            for (int y = rect.top + 4; y < rect.top + 14; y++)
                for (int x = rect.left + 4; x < rect.left + 14; x++) Image.Pixels[y * 600 + x] = Marker;
        }
        DWORD At(int x, int y) { GdiFlush(); return Image.Pixels[y * 600 + x]; }
    };
    RECT ItemRect(int index)
    {
        RECT rect = {LVIR_BOUNDS, 0, 0, 0};
        Require(SendMessageW(g_list, LVM_GETITEMRECT, index, reinterpret_cast<LPARAM>(&rect)) != 0, "item rectangle unavailable");
        return rect;
    }
    LRESULT Stage(HDC dc, DWORD stage, int index = 0)
    {
        NMLVCUSTOMDRAW draw = {};
        draw.nmcd.hdr = {g_list, 1, NM_CUSTOMDRAW};
        draw.nmcd.dwDrawStage = stage;
        draw.nmcd.dwItemSpec = index;
        draw.nmcd.hdc = dc;
        return SendMessageW(g_defView, WM_NOTIFY, 1, reinterpret_cast<LPARAM>(&draw));
    }
    void Frame(Surface& surface) { Stage(surface.Image.Dc, CDDS_PREPAINT); Stage(surface.Image.Dc, CDDS_POSTPAINT); GdiFlush(); }
    void Reset()
    {
        DestroyGhost(); g_drag = DragMode::None; g_dragFence = -1;
        g_previewRetired = 0; g_previewRetireTimeouts = 0;
        SetWindowSubclass(g_list, ListProc, SubclassId, 0);
        g_icons.Reset();
        g_backdrop.Reset(); g_capturing = false; g_passthrough = false; g_surfaceDirty = false; g_capturingDragIcons = false; g_ensuringItemKeys = false; g_needsWakePaint = false;
        g_observedFrames = 0; g_iconUploads = 0;
        KillTimer(g_list, PaintBatchTimer); g_paintBatchDepth = 0; g_paintDeferred = false; g_batchMoves = false;
        g_drawDepth = 0; g_buffering = false; g_replaying = false; g_currentListMessage = 0; g_itemKeys.clear();
        g_scrollFence = -1; g_wheelFence = -1; g_wheelRemainder = 0;
        g_itemLayoutReusable = false;
        // Tests run without a controller, so fence moves and scrolls of earlier tests wait for delivery.
        KillTimer(g_list, NoticeTimer); g_notices.clear();
        g_state.DiagnosticMode = 0;
        KillTimer(g_list, FrameTimer); g_lastFrame = 0; g_forceFrame = false; g_framePending = false;
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
        g_state.HiddenAll = 0;
        g_state.PresentationOpacity = 255;
        g_previewActive = false;
        g_state.Count = 1;
        g_state.OwnerCount = 0;
        g_hoverFence = -1;
        g_iconDragging = false;
        KillTimer(g_list, HoverTimer);
        g_clearOnly = false;
        g_state.Fences[0] = {40, 30, 430, 260, 0, 0, 1, 0xC01E1E2A, 0x40202020, 0xFFFFFFFF, L"Regression"};
        SendMessageW(g_list, LVM_SETITEMPOSITION, 0, MAKELPARAM(100, 100));
        g_icons.Reset();
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
    }
    void RetainedIcon()
    {
        Reset(); Surface surface;
        RECT item = ItemRect(0); surface.Mark(item);
        Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "retained glyph overwritten by fence");
        DWORD body = surface.At(420, 200);
        Require((body >> 24) == 192, "fence background was not rendered");
        for (int pass = 0; pass < 20; pass++) Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "repeated paints damaged retained glyph");
        Require(surface.At(420, 200) == body, "background opacity accumulated");
    }
    void MovedIcon()
    {
        Reset(); Surface surface; RECT before = ItemRect(0); surface.Mark(before); Frame(surface);
        for (int pass = 0; pass < 30; pass++)
        {
            SendMessageW(g_list, LVM_SETITEMPOSITION, 0, MAKELPARAM(100 + pass % 2 * 80, 100));
            int saved = SaveDC(surface.Image.Dc);
            IntersectClipRect(surface.Image.Dc, 60, 50, 450, 280);
            Frame(surface);
            RestoreDC(surface.Image.Dc, saved);
            RECT after = ItemRect(0);
            Require(surface.At(after.left + 5, after.top + 5) == Marker, "moved glyph was not retained");
        }
    }
    void ChangedItem()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        Stage(surface.Image.Dc, CDDS_PREPAINT);
        Stage(surface.Image.Dc, CDDS_ITEMPREPAINT);
        Require(surface.At(item.left + 5, item.top + 5) == 0, "dirty item must start transparent");
        surface.Mark(item); // What Explorer's default item drawing supplies, including its actual alpha.
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "updated glyph was not retained");
    }
    void HideRestoreAndRemove()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        g_state.Fences[0].RolledUp = 1; Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == 0, "rolled-up icon remains visible");
        g_state.Fences[0].RolledUp = 0; Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "rolled-up icon did not return");
        g_state.HiddenAll = 1; Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == 0, "quick-hidden icon remains visible");
        g_state.HiddenAll = 0; g_clearOnly = true; Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "detaching lost the icon");
        Require(surface.At(420, 200) == 0, "detaching left fence background pixels");
    }
    void StableIds()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        LVITEMW insert = {}; insert.mask = LVIF_TEXT; insert.iItem = 0; wchar_t title[] = L"New icon"; insert.pszText = title;
        SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&insert));
        SendMessageW(g_list, LVM_SETITEMPOSITION, 0, MAKELPARAM(450, 30));
        Frame(surface);
        RECT oldIcon = ItemRect(1);
        Require(surface.At(oldIcon.left + 5, oldIcon.top + 5) == Marker, "index change assigned pixels to the wrong item");
        SendMessageW(g_list, LVM_DELETEITEM, 0, 0);
    }
    void TranslucentEdges()
    {
        Reset(); Surface surface; RECT item = ItemRect(0);
        surface.Image.Pixels[(item.top + 5) * 600 + item.left + 5] = 0x80402010;
        Frame(surface);
        DWORD composed = surface.At(item.left + 5, item.top + 5);
        for (int pass = 0; pass < 30; pass++) Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == composed, "antialiased glyph alpha accumulated");
    }
    void ComplexClip()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        DWORD expected = surface.At(item.left + 5, item.top + 5);
        HRGN a = CreateRectRgn(item.left, item.top, item.left + 8, item.bottom);
        HRGN b = CreateRectRgn(item.left + 12, item.top, item.right, item.bottom);
        CombineRgn(a, a, b, RGN_OR);
        SelectClipRgn(surface.Image.Dc, a);
        Frame(surface);
        SelectClipRgn(surface.Image.Dc, nullptr);
        Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == expected && surface.At(item.left + 10, item.top + 5) == expected,
            "clipped reads contaminated untouched cached pixels");
        DeleteObject(a); DeleteObject(b);
    }
    void HoverReveal()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        g_state.Fences[0].RolledUp = 1; Frame(surface);
        for (int pass = 0; pass < 30; pass++)
        {
            UpdateHover(POINT{100, 100});
            Require(g_hoverFence == -1, "collapsed body must not open on its own");
            UpdateHover(POINT{100, 40}); Frame(surface);
            Require(g_hoverFence == 0 && !IsItemHidden(0), "header hover must reveal icons");
            Require(surface.At(item.left + 5, item.top + 5) == Marker, "revealed glyph was lost");
            UpdateHover(POINT{100, 100}); Frame(surface);
            Require(g_hoverFence == 0, "moving into the revealed body must keep it open");
            UpdateHover(POINT{500, 280}); Frame(surface);
            Require(g_hoverFence == -1 && IsItemHidden(0), "leaving must hide the rolled icons");
            Require(surface.At(item.left + 5, item.top + 5) == 0, "collapsed glyph remains visible");
        }
        Require(g_state.Fences[0].RolledUp == 1, "hover must not change the persisted roll state");
        g_state.Fences[0].RolledUp = 0; Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "reveal cycles corrupted the retained icon");
    }
    void HoverPolicy()
    {
        Reset(); g_state.Fences[0].RolledUp = 1; g_state.Fences[0].ExpandOnHover = 0;
        UpdateHover(POINT{100, 40}); Require(g_hoverFence == -1, "disabled reveal must stay disabled");
        g_state.Fences[0].ExpandOnHover = 1; g_state.HiddenAll = 1;
        UpdateHover(POINT{100, 40}); Require(g_hoverFence == -1, "quick-hidden fence must not reveal");
        g_state.Fences[0].KeepVisible = 1;
        Require(IsItemHidden(0), "quick-hide exemption must not unroll a collapsed fence");
        UpdateHover(POINT{100, 40}); Require(g_hoverFence == 0 && !IsItemHidden(0), "exempt fence may reveal on hover");
        g_iconDragging = true; UpdateHover(POINT{500, 280});
        Require(g_hoverFence == 0, "source must stay visible during Explorer's nested drag loop");
        g_iconDragging = false; UpdateHover(POINT{500, 280});
        Require(g_hoverFence == -1, "source may close after the drag");
        g_state.HiddenAll = 0; g_state.Count = 2;
        g_state.Fences[1] = g_state.Fences[0]; g_state.Fences[1].RolledUp = 0;
        UpdateHover(POINT{100, 40}); Require(g_hoverFence == -1, "a foreground fence must block a covered header");
    }
    void AnchorSnap()
    {
        Reset(); g_state.AlignToGrid = 1; g_state.CellWidth = 76; g_state.CellHeight = 85;
        g_state.GridOriginX = 22; g_state.GridOriginY = 2; g_state.Padding = 6; g_state.AnchorInset = 22;
        RECT rect = {1000, 200, 1316, 408}; SnapMove(rect);
        Require((rect.left + 6 + 22 - 22) % 76 == 0, "drag snapping ignored the image inset");
        Require((rect.top + 32 + 3 - 2) % 85 == 0, "vertical drag snap changed");
        Require(rect.right - rect.left == 4 * 76 + 12, "the inset consumed an icon column");
        RECT again = rect; SnapMove(again); Require(EqualRect(&rect, &again), "native anchor snap is not stable");
        g_state.AlignToGrid = 0;
    }
    void AttachmentReentrancy()
    {
        int entries = 0;
        g_attached = false;
        WithAttachmentGuard([&]
        {
            entries++;
            WithAttachmentGuard([&] { entries++; });
            Require(g_attaching, "a nested attempt released the outer attachment guard");
        });
        Require(entries == 1 && !g_attaching, "pumped messages re-entered attachment");
        try { WithAttachmentGuard([] { throw std::runtime_error("attachment interrupted"); }); }
        catch (const std::runtime_error&) { }
        Require(!g_attaching, "an interrupted attempt permanently blocked attachment");
        WithAttachmentGuard([&] { entries++; });
        Require(entries == 2, "attachment cannot retry after an unsuccessful attempt");
        g_attached = true;
        WithAttachmentGuard([&] { entries++; });
        Require(entries == 2, "an already attached module attempted attachment again");
        g_attached = false;
    }
    void CachedDragLayout()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item);
        int lookups = 0;
        auto identity = [&](int index) { lookups++; return ItemIdentity(index, nullptr); };
        Require(g_icons.Begin(g_list, surface.Image.Dc, [](int) { return false; }, identity), "initial icon snapshot failed");
        g_icons.End(surface.Image.Dc, [](HDC) {});
        for (int frame = 0; frame < 120; frame++)
        {
            Require(g_icons.Begin(g_list, surface.Image.Dc, [](int) { return false; }, identity, true), "cached drag frame failed");
            g_icons.End(surface.Image.Dc, [](HDC) {});
        }
        Require(lookups == 1, "drag frames repeated shell identity lookups");
        SendMessageW(g_list, LVM_SETITEMPOSITION, 0, MAKELPARAM(180, 100));
        Require(g_icons.Begin(g_list, surface.Image.Dc, [](int) { return false; }, identity, true), "changed layout failed");
        Require(lookups == 2, "a changed position did not invalidate the cached layout");
        g_icons.End(surface.Image.Dc, [](HDC) {});
    }
    void PreviewIncludesIcons()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        ArgbSurface preview(390, 230); preview.Clear();
        RECT body = BodyRect(g_state.Fences[0]);
        g_icons.BlendIcons(preview.Dc, 255, &body, POINT{-40, -30});
        GdiFlush();
        Require(preview.Pixels[(item.top + 5 - 30) * 390 + item.left + 5 - 40] == Marker, "drag snapshot omitted the actual icon glyph");
    }
    void OledFadePreservesIcons()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        for (int cycle = 0; cycle < 8; cycle++)
        {
            g_state.PresentationOpacity = 128; Frame(surface);
            Require(surface.At(item.left + 5, item.top + 5) != Marker, "OLED dimming did not affect icons");
            g_state.PresentationOpacity = 0; Frame(surface);
            Require(surface.At(item.left + 5, item.top + 5) == 0 && surface.At(420, 200) == 0, "OLED sleep left static fence or icon pixels");
            g_state.PresentationOpacity = 255; Frame(surface);
            Require(surface.At(item.left + 5, item.top + 5) == Marker, "waking baked faded pixels into the icon cache");
        }
        g_state.PresentationOpacity = 0; g_state.Fences[0].KeepVisible = 1; Frame(surface);
        Require(IsItemHidden(0), "a manual quick-hide exception bypassed OLED sleep");
        g_state.PresentationOpacity = 255;
    }
    void SmoothDrag()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        BeginDrag(DragMode::Move, 0, 0, POINT{100, 40});
        RECT sourceItem = ItemRect(0);
        Require(g_dragIcons && g_dragIcons->Pixels[(sourceItem.top + 5 - g_dragOriginal.top) * g_dragIcons->Width + sourceItem.left + 5 - g_dragOriginal.left] == Marker,
            "beginning a drag did not snapshot the icon glyph");
        g_state.AlignToGrid = 1; g_state.CellWidth = 76; g_state.CellHeight = 85;
        g_state.GridOriginX = 22; g_state.GridOriginY = 2; g_state.Padding = 6; g_state.AnchorInset = 22;
        LARGE_INTEGER frequency, start, end; QueryPerformanceFrequency(&frequency); QueryPerformanceCounter(&start);
        for (int pixel = 1; pixel <= 120; pixel++)
        {
            UpdateDrag(POINT{100 + pixel, 40 + pixel / 2});
            Require(g_dragRect.left == g_dragOriginal.left + pixel, "dragging still jumps by whole icon cells");
        }
        QueryPerformanceCounter(&end);
        double elapsed = (end.QuadPart - start.QuadPart) * 1000.0 / frequency.QuadPart;
        std::printf("Drag benchmark: 120 native updates %.2f ms\n", elapsed);
        ListProc(g_list, g_stateMessage, g_token, 0, SubclassId, 0);
        Require(g_drag == DragMode::Move && g_stateDeferred, "a background state update cancelled the drag");
        EndDrag(false); DestroyGhost();
        Require(!g_previewActive && g_drag == DragMode::None, "cancel did not restore the source fence");
        g_state.AlignToGrid = 0;
    }
    void OledInputWake()
    {
        Reset(); g_state.PresentationOpacity = 0;
        ListProc(g_list, WM_MOUSEMOVE, 0, MAKELPARAM(500, 280), SubclassId, 0);
        Require(g_state.PresentationOpacity == 255, "desktop input did not restore visibility immediately");
    }
    void DiagnosticOptIn()
    {
        Reset();
        UINT command = RegisterWindowMessageW(DiagnosticDragMessage);
        g_state.DiagnosticMode = 0;
        WPARAM tokenHi = g_token & ~WPARAM{0xFFFF};
        Require(ListProc(g_list, command, tokenHi | 1, MAKELPARAM(100, 40), SubclassId, 0) == 0 && g_drag == DragMode::None,
            "normal controller accepted diagnostic dragging");
        g_state.DiagnosticMode = 1;
        Require(ListProc(g_list, command, (tokenHi ^ 0x10000ULL) | 1, MAKELPARAM(100, 40), SubclassId, 0) == 0 && g_drag == DragMode::None,
            "diagnostic drag accepted a foreign token");
        Require(ListProc(g_list, command, tokenHi | 1, MAKELPARAM(100, 40), SubclassId, 0) == 1 && g_drag == DragMode::Move,
            "opted-in controller did not enter the production drag path");
        Require(GetCapture() != g_list, "diagnostic dragging captured real pointer input");
        ListProc(g_list, command, tokenHi | 4, 0, SubclassId, 0);
        g_state.DiagnosticMode = 0;
        Require(g_drag == DragMode::None, "diagnostic cancellation did not end the drag");
    }
    int redrawRequests, geometryRequests;
    LRESULT CALLBACK CountRedraws(HWND window, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == LVM_REDRAWITEMS) redrawRequests++;
        if (message == LVM_GETITEMRECT) geometryRequests++;
        return DefSubclassProc(window, message, wParam, lParam);
    }
    void BatchedInvalidation()
    {
        Reset();
        for (int index = 1; index <= 30; index++)
        {
            LVITEMW item = {}; wchar_t title[] = L"Batch member";
            item.mask = LVIF_TEXT | LVIF_IMAGE; item.iItem = index; item.pszText = title; item.iImage = 0;
            SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item));
            SendMessageW(g_list, LVM_SETITEMPOSITION, index, MAKELPARAM(60 + index % 6 * 60, 80 + index / 6 * 30));
        }
        redrawRequests = 0; geometryRequests = 0;
        SetWindowSubclass(g_list, CountRedraws, 0x4241, 0);
        ForgetArea(RECT{0, 0, 600, 300});
        RedrawAllItems();
        Require(redrawRequests == 0 && geometryRequests == 0, "retained-surface invalidation queried or redrew every owner-data item");
        g_layered = false;
        ForgetArea(RECT{0, 0, 600, 300});
        g_layered = true;
        RemoveWindowSubclass(g_list, CountRedraws, 0x4241);
        for (int index = 30; index >= 1; index--) SendMessageW(g_list, LVM_DELETEITEM, index, 0);
        Require(redrawRequests == 1, "the classic fallback issued a redraw request per icon instead of one batch");
    }
    void PrecisePacing()
    {
        PreviewPacer pacer;
        pacer.Reset(1000000, 60);
        Require(pacer.Due(0), "the first preview should render immediately");
        pacer.Presented(0);
        Require(!pacer.Due(16000) && pacer.Due(16667), "60 Hz deadline is not precise");
        Require(pacer.DelayMilliseconds(5000) == 12, "the timer must wait only the remaining interval");
        pacer.Reset(1000000, 60);
        int frames = 0;
        for (int input = 0; input < 120; input++) if (pacer.Due(input * 8334LL)) { pacer.Presented(input * 8334LL); frames++; }
        Require(frames == 60, "120 Hz input should produce 60 evenly spaced frames on a 60 Hz monitor");
        pacer.Reset(1000000, 144); frames = 0;
        for (int input = 0; input < 1000; input++) if (pacer.Due(input * 1000LL)) { pacer.Presented(input * 1000LL); frames++; }
        Require(frames >= 142 && frames <= 144, "high-refresh previews are still limited to coarse 16 ms ticks");
    }
    void MonitorEdgeSnapping()
    {
        RECT area = {-1920, -200, 0, 840}; // Negative monitor origin, taskbar excluded.
        for (int corner = 0; corner < 4; corner++)
        {
            int x = corner & 1 ? area.right - 400 - 9 : area.left + 9;
            int y = corner & 2 ? area.bottom - 300 - 11 : area.top + 11;
            RECT snapped = SnapEdges(RECT{x, y, x + 400, y + 300}, area, 16);
            Require((corner & 1 ? snapped.right == area.right : snapped.left == area.left) &&
                (corner & 2 ? snapped.bottom == area.bottom : snapped.top == area.top), "a corner failed to snap to both work-area edges");
            Require(snapped.right - snapped.left == 400 && snapped.bottom - snapped.top == 300, "snapping resized the fence");
        }
        RECT free = {-1400, 200, -1000, 500};
        RECT unchanged = SnapEdges(free, area, 16);
        Require(EqualRect(&free, &unchanged), "distant edges attracted the fence");
        RECT escaped = SnapEdges(RECT{-1903, 0, -1503, 300}, area, 16);
        Require(escaped.left == -1903, "the fence could not escape the magnetic threshold");
        RECT outside = SnapEdges(RECT{-1928, -210, -1528, 90}, area, 16);
        Require(outside.left == area.left && outside.top == area.top, "small overshoots failed to snap back");
        RECT scaled = SnapEdges(RECT{-1898, -178, -1498, 122}, area, 24);
        Require(scaled.left == area.left && scaled.top == area.top, "scaled threshold failed");
    }
    void IdleIdentityCache()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0));
        g_profile = {}; g_state.DiagnosticMode = 1;
        Frame(surface);
        geometryRequests = 0;
        SetWindowSubclass(g_list, CountRedraws, 0x4241, 0);
        for (int frame = 0; frame < 80; frame++) Frame(surface);
        RemoveWindowSubclass(g_list, CountRedraws, 0x4241);
        Require(g_profile.Identities == 1, "post-drop paints repeated identity lookups for an unchanged layout");
        Require(geometryRequests == 0, "unchanged paints re-queried owner-data geometry and could re-invalidate the list");
        SendMessageW(g_list, LVM_DELETEITEM, 0, 0);
        LVITEMW item = {}; wchar_t title[] = L"Replacement";
        item.mask = LVIF_TEXT | LVIF_IMAGE; item.pszText = title; item.iImage = 0;
        SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item));
        SendMessageW(g_list, LVM_SETITEMPOSITION, 0, MAKELPARAM(60, 80));
        Frame(surface);
        Require(g_profile.Identities > 1, "same-count replacement failed to invalidate item identities");
        int afterReplacement = g_profile.Identities;
        for (int frame = 0; frame < 80; frame++) Frame(surface);
        Require(g_profile.Identities == afterReplacement, "replacement layout failed to become reusable");
        g_state.DiagnosticMode = 0;
    }
    void PumpedPaintBatch()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        UINT message = RegisterWindowMessageW(PaintBatchMessage);
        LONG_PTR oldStyle = GetWindowLongPtrW(g_list, GWL_STYLE);
        SetWindowLongPtrW(g_list, GWL_STYLE, oldStyle | WS_VISIBLE);
        WPARAM owner = g_token;
        Require(ListProc(g_list, message, owner + 1, 1, SubclassId, 0) == -1, "an unrelated process paused the desktop");
        Require(ListProc(g_list, message, owner, 1, SubclassId, 0) == 1, "paint transaction was refused");
        ListProc(g_list, message, owner, 1, SubclassId, 0);
        for (int paint = 0; paint < 80; paint++) ListProc(g_list, WM_PAINT, 0, 0, SubclassId, 0);
        Require(g_paintDeferred && g_paintBatchDepth == 2, "pumped paints were not coalesced");
        ListProc(g_list, message, owner, 0, SubclassId, 0);
        Require(g_paintBatchDepth == 1 && g_paintDeferred, "a nested transaction ended the outer batch");
        ListProc(g_list, message, owner, 0, SubclassId, 0);
        Require(g_paintBatchDepth == 0 && !g_paintDeferred, "the final transaction failed to release repainting");
        Require(GetWindowLongPtrW(g_list, GWL_STYLE) & WS_VISIBLE, "batching failed to restore window visibility");
        Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "batching lost retained icon pixels");
        ListProc(g_list, message, owner, 1, SubclassId, 0);
        ListProc(g_list, WM_PAINT, 0, 0, SubclassId, 0);
        ListProc(g_list, WM_TIMER, PaintBatchTimer, 0, SubclassId, 0);
        Require(g_paintBatchDepth == 0 && !g_paintDeferred, "the safety timeout failed to restore repainting");
        g_drag = DragMode::Move;
        Require(ListProc(g_list, message, owner, 1, SubclassId, 0) == 1, "a periodic read could not batch paints during fence movement");
        ListProc(g_list, WM_PAINT, 0, 0, SubclassId, 0);
        Require(g_paintDeferred, "periodic reads still repainted between every query during movement");
        ListProc(g_list, message, owner, 0, SubclassId, 0);
        g_drag = DragMode::None;
        SetWindowLongPtrW(g_list, GWL_STYLE, oldStyle);
        Require(ListProc(g_list, message, owner, 1, SubclassId, 0) == -4, "a previously hidden window entered a redraw transaction");
    }
    void SnapshotKeys()
    {
        Require(IdentityKey(L"") == 0xCBF29CE484222325ULL, "empty native key differs from managed key");
        Require(IdentityKey(L"C:\\Desk\\Game.lnk") == 0xC5C232E2528E016CULL, "ASCII native key differs from managed key");
        Require(IdentityKey(L"C:\\Desk\\\u00C4pfel \U0001F3AE.lnk") == 0x6087999A8E063B06ULL, "UTF-16 native key differs from managed key");
        UINT message = RegisterWindowMessageW(SnapshotMessage);
        Require(ListProc(g_list, message, g_token + 1, 0, SubclassId, 0) == 0, "unrelated process requested a desktop snapshot");
    }
    void CoalescedFrames()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        int begun = g_beginFrames;
        for (int paint = 0; paint < 80; paint++) ListProc(g_list, WM_PAINT, 0, 0, SubclassId, 0);
        Require(g_framePending && g_beginFrames == begun, "a queued repaint storm bypassed frame pacing");
        ListProc(g_list, WM_TIMER, FrameTimer, 0, SubclassId, 0);
        Require(!g_framePending && g_forceFrame, "the final repaint was not requested");
        Frame(surface);
        Require(g_beginFrames == begun + 1 && !g_forceFrame, "the final state was not composed once");
    }
    void NestedPaintPasses()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        UINT message = g_currentListMessage; auto serial = g_currentPaintSerial;
        g_currentListMessage = WM_PAINT; g_currentPaintSerial = 42; g_composedPaintSerial = 42;
        g_lastFrame = Ticks() - Frequency(); g_forceFrame = true;
        int begun = g_beginFrames;
        Frame(surface);
        Require(g_beginFrames == begun && g_framePending, "a late nested custom-draw pass recomposed the whole desktop");
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "replaying a nested pass lost icon pixels");
        ListProc(g_list, WM_TIMER, FrameTimer, 0, SubclassId, 0);
        g_currentPaintSerial = 43; Frame(surface);
        Require(g_beginFrames == begun + 1, "the next independent paint did not refresh the final state");
        g_currentListMessage = message; g_currentPaintSerial = serial;
    }
    void DeferredComposition()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        int begun = g_beginFrames;
        QueueFrame();
        for (int paint = 0; paint < 80; paint++) ListProc(g_list, WM_PAINT, 0, 0, SubclassId, 0);
        Require(g_framePosted && g_beginFrames == begun, "deferred position updates recomposed a frame per item");
        ListProc(g_list, FlushFrameMessage(), g_token, 0, SubclassId, 0);
        Require(!g_framePosted && g_forceFrame, "the queued final frame did not release repainting");
        Frame(surface);
        Require(g_beginFrames == begun + 1, "the final queued frame was not rendered");
        QueueFrame(); ListProc(g_list, WM_TIMER, FlushFrameTimer, 0, SubclassId, 0);
        Require(!g_framePosted, "the deferred frame safety timeout failed");
    }
    void CachedPresentationPixels()
    {
        Reset(); Surface source; RECT item = ItemRect(0); source.Mark(item); Frame(source);
        ArgbSurface target(600, 300); target.Clear();
        const DWORD untouched = 0xFF123456;
        GdiFlush(); std::fill(target.Pixels, target.Pixels + 600 * 300, untouched);
        HRGN first = CreateRectRgn(item.left, item.top, item.right, item.bottom);
        HRGN second = CreateRectRgn(410, 180, 530, 240);
        CombineRgn(first, first, second, RGN_OR); SelectClipRgn(target.Dc, first);
        for (int replay = 0; replay < 20; replay++) Require(g_icons.Present(target.Dc), "cached presentation failed");
        GdiFlush();
        Require(target.Pixels[(item.top + 5) * 600 + item.left + 5] == Marker, "cached glyph alpha or orientation changed");
        Require(target.Pixels[200 * 600 + 420] == source.At(420, 200), "cached translucent fence alpha changed");
        Require(target.Pixels[200 * 600 + 500] == 0, "transparent space outside occupied rectangles was not cleared");
        Require(target.Pixels[280 * 600 + 550] == untouched, "a complex clip overwrote an untouched region");
        SelectClipRgn(target.Dc, nullptr); DeleteObject(first); DeleteObject(second);
    }
    void OverlappingOwnership()
    {
        Reset();
        auto app = IdentityKey(L"C:\\Desk\\App.lnk"), game = IdentityKey(L"C:\\Desk\\Game.lnk");
        g_state.OwnerCount = 2; g_state.Owners[0] = {app, 0}; g_state.Owners[1] = {game, 1};
        Require(OwnerOfKey(app) == 0 && OwnerOfKey(game) == 1 && OwnerOfKey(IdentityKey(L"C:\\Desk\\Loose.lnk")) == -1,
            "overlapping fence rectangles changed ownership or included a loose desktop item");
        g_state.OwnerCount = 0;
    }
    void ReentrantCustomDraw()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        g_forceFrame = true;
        Stage(surface.Image.Dc, CDDS_PREPAINT);
        Stage(surface.Image.Dc, CDDS_PREPAINT);
        Stage(surface.Image.Dc, CDDS_ITEMPREPAINT); surface.Mark(item);
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        Require(g_drawDepth == 1 && g_buffering, "nested completion consumed the active outer frame");
        // The outer Explorer pass still owns this DC and can replace the nested output with its icon-only plane.
        RECT full = {0, 0, 600, 300};
        FillRect(surface.Image.Dc, &full, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
        surface.Mark(item);
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        Require((surface.At(420, 200) >> 24) == 192, "a nested paint consumed the outer completion and left only icons");
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "outer completion lost the retained glyph");
        Require(g_drawDepth == 0 && !g_buffering, "completed paint retained stale nesting state");
    }
    void CachedDrawCompletion()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        g_currentListMessage = WM_PAINT; g_forceFrame = false; g_lastFrame = Ticks();
        LRESULT flags = Stage(surface.Image.Dc, CDDS_PREPAINT);
        Require(!(flags & CDRF_SKIPDEFAULT) && (flags & CDRF_NOTIFYPOSTPAINT) && (flags & CDRF_NOTIFYITEMDRAW),
            "a cached control pre-paint bypassed Explorer's paint lifecycle");
        // Common controls may erase/replace their target after PREPAINT. The final presentation belongs in POSTPAINT.
        RECT full = {0, 0, 600, 300}; FillRect(surface.Image.Dc, &full, static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH)));
        Require(Stage(surface.Image.Dc, CDDS_ITEMPREPAINT) & CDRF_SKIPDEFAULT, "cached glyphs were painted twice");
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        g_currentListMessage = 0;
        Require((surface.At(420, 200) >> 24) == 192, "cached completion omitted the fence background");
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "cached completion omitted the retained glyph");
        Require(g_drawDepth == 0, "cached completion retained an active paint");
    }
    struct ExtraItems
    {
        explicit ExtraItems(int count)
        {
            for (int i = 0; i < count; i++)
            {
                LVITEMW item = {}; wchar_t title[] = L"Viewport item";
                item.mask = LVIF_TEXT | LVIF_IMAGE; item.iItem = i + 1; item.pszText = title; item.iImage = 0;
                Require(SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item)) >= 0, "test item insertion failed");
            }
        }
        ~ExtraItems()
        {
            while (SendMessageW(g_list, LVM_GETITEMCOUNT, 0, 0) > 1)
                SendMessageW(g_list, LVM_DELETEITEM, 1, 0);
            g_state.OwnerCount = 0;
        }
    };
    void ViewportScrolling()
    {
        Reset(); ExtraItems extra(8);
        g_state.CellWidth = 75; g_state.CellHeight = 75; g_state.AlignToGrid = 0;
        auto& fence = g_state.Fences[0];
        fence.Right = 270; fence.Bottom = 235; fence.Columns = 2; fence.VisibleRows = 2;
        fence.ItemCount = 8; fence.ScrollRow = 0; fence.SlotLeft = 50; fence.SlotTop = 70;
        g_state.OwnerCount = 8;
        for (int i = 0; i < 8; i++)
            g_state.Owners[i] = {static_cast<unsigned int>(SendMessageW(g_list, LVM_MAPINDEXTOID, i, 0)), 0, i};
        POINT loose = {490, 80}; SendMessageW(g_list, LVM_SETITEMPOSITION32, 8, reinterpret_cast<LPARAM>(&loose));
        Require(PositionViewport(0), "initial viewport positioning failed");
        for (int pass = 0; pass < 12; pass++)
        {
            Require(ScrollFence(0, pass % 2 ? 0 : 999), "scroll failed");
            Require(fence.ScrollRow == (pass % 2 ? 0 : 2), "scroll did not clamp to the content range");
            for (int i = 0; i < 8; i++)
            {
                POINT actual = {}, expected = ViewportPosition(g_state, i);
                SendMessageW(g_list, LVM_GETITEMPOSITION, i, reinterpret_cast<LPARAM>(&actual));
                Require(actual.x == expected.x && actual.y == expected.y, "a real list item failed to follow its viewport row");
            }
        }
        POINT actual = {}; SendMessageW(g_list, LVM_GETITEMPOSITION, 8, reinterpret_cast<LPARAM>(&actual));
        Require(actual.x == loose.x && actual.y == loose.y, "scroll moved an unrelated desktop item");
        Require(WheelScroll({100, 100}, -60) && fence.ScrollRow == 0, "a partial wheel notch moved too early");
        Require(WheelScroll({100, 100}, -60) && fence.ScrollRow > 0, "high-resolution wheel deltas were discarded");
        Require(!WheelScroll({550, 270}, -120), "a wheel outside fences was intercepted");
        RevealItem(g_state.Owners[0].Key);
        Require(fence.ScrollRow == 0, "keyboard reveal did not restore the first row");
        RevealItem(g_state.Owners[7].Key);
        Require(fence.ScrollRow == 2, "keyboard reveal did not expose the last row");
        g_itemKeys[0] = g_state.Owners[0].Key;
        MSG pending = {};
        while (PeekMessageW(&pending, g_list, RevealItemMessage(), RevealItemMessage(), PM_REMOVE)) {}
        NMLISTVIEW change = {}; change.hdr = {g_list, 1, LVN_ITEMCHANGED}; change.iItem = 0;
        change.uChanged = LVIF_STATE; change.uNewState = LVIS_SELECTED;
        SendMessageW(g_defView, WM_NOTIFY, 1, reinterpret_cast<LPARAM>(&change));
        Require(!PeekMessageW(&pending, g_list, RevealItemMessage(), RevealItemMessage(), PM_REMOVE), "bulk selection queued a scroll for every selected item");
        change.uOldState = LVIS_SELECTED; change.uNewState = LVIS_SELECTED | LVIS_FOCUSED;
        SendMessageW(g_defView, WM_NOTIFY, 1, reinterpret_cast<LPARAM>(&change));
        Require(PeekMessageW(&pending, g_list, RevealItemMessage(), RevealItemMessage(), PM_REMOVE) != 0, "keyboard focus did not request its row");
        DispatchMessageW(&pending);
        Require(fence.ScrollRow == 0, "keyboard focus failed to reveal the actual first row");
    }
    void DragPendingLayout()
    {
        Reset(); g_itemLayoutReusable = false; QueueFrame();
        BeginDrag(DragMode::Move, 0, 0, {100, 45}, false);
        Require(!g_itemLayoutReusable, "drag capture declared an unpainted layout reusable");
        Require(!g_framePosted, "drag capture left the current layout paint deferred");
        EndDrag(false);
    }
    void PreviewOwnership()
    {
        Reset(); ExtraItems extra(1);
        POINT next = {220, 100}; SendMessageW(g_list, LVM_SETITEMPOSITION32, 1, reinterpret_cast<LPARAM>(&next));
        g_state.Count = 2; g_state.Fences[1] = g_state.Fences[0]; g_state.OwnerCount = 2;
        for (int i = 0; i < 2; i++) g_state.Owners[i] = {static_cast<unsigned int>(SendMessageW(g_list, LVM_MAPINDEXTOID, i, 0)), i, 0};
        Surface source; RECT first = ItemRect(0), second = ItemRect(1);
        Stage(source.Image.Dc, CDDS_PREPAINT);
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 0); GdiFlush(); source.Mark(first);
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 1); GdiFlush(); source.Mark(second);
        Stage(source.Image.Dc, CDDS_POSTPAINT);
        ArgbSurface preview(600, 300); preview.Clear(); RECT body = BodyRect(g_state.Fences[0]);
        g_icons.BlendIcons(preview.Dc, 255, &body, {}, [](int index) { return ItemOwner(index) == 0; });
        GdiFlush();
        Require(preview.Pixels[(first.top + 5) * 600 + first.left + 5] == Marker, "preview omitted its own icon");
        Require(preview.Pixels[(second.top + 5) * 600 + second.left + 5] == 0, "preview captured a neighboring fence's icon");
    }
    void OrdinaryPaintIsReadOnly()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0));
        Require(PrepareIconSurface(surface.Image.Dc, false), "the unchanged layout was not prepared");
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "native backdrop failed");
        Require(g_backdrop.Ready(), "native backdrop is not ready");
        GdiFlush(); std::vector<DWORD> original(surface.Image.Pixels, surface.Image.Pixels + 600 * 300);
        for (int frame = 0; frame < 100; frame++) Frame(surface);
        Require(std::equal(original.begin(), original.end(), surface.Image.Pixels), "ordinary Explorer painting erased or replaced its icon target");
        Require(g_observedFrames == 100 && g_iconUploads == 0, "ordinary paints uploaded our full icon plane");
        Require(g_backdrop.Updates == 1, "ordinary paints repeatedly redrew the fence background");
        Require(!g_framePending && !g_framePosted, "ordinary paints scheduled another repaint");
        Require(SendMessageW(g_backdrop.Window(), WM_NCHITTEST, 0, 0) == HTTRANSPARENT, "the backdrop intercepted desktop input");
        g_backdrop.Reset();
    }
    void RefreshRepairClearsDisplacedGlyphs()
    {
        Reset(); Surface surface; RECT original = ItemRect(0); surface.Mark(original); Frame(surface);
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        // Refresh can temporarily reveal an item at a free desktop cell. The controller restores its saved slot,
        // but those temporary pixels must be removed even when Explorer supplies no item draw at the old position.
        POINT displaced = {470, 220};
        SendMessageW(g_list, LVM_SETITEMPOSITION32, 0, reinterpret_cast<LPARAM>(&displaced));
        RECT stray = ItemRect(0); surface.Mark(stray);
        POINT restored = {100, 100}; SendMessageW(g_list, LVM_SETITEMPOSITION32, 0, reinterpret_cast<LPARAM>(&restored));
        ListProc(g_list, FlushFrameMessage(), 0, 0, SubclassId, 0);
        Frame(surface);
        Require(surface.At(stray.left + 5, stray.top + 5) == 0, "refresh repair left a displaced icon painted outside its restored fence");
        Require(surface.At(original.left + 5, original.top + 5) == Marker, "refresh repair lost the glyph at its saved slot");
        g_backdrop.Reset();
    }
    void ForcedCompositionClearsRetainedTrails()
    {
        Reset(); Surface surface; RECT item = ItemRect(0); surface.Mark(item); Frame(surface);
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        surface.Image.Pixels[220 * 600 + 470] = Marker;
        g_forceFrame = true;
        Frame(surface);
        Require(surface.At(470, 220) == 0, "a forced composition was consumed without replacing the stale Explorer target");
        Require(surface.At(item.left + 5, item.top + 5) == Marker, "the forced composition lost a retained glyph");
        g_backdrop.Reset();
    }
    void ExplorerRefreshResumesRecovery()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        g_itemLayoutReusable = true;
        for (int guard = 0; guard < 3; guard++)
        {
            g_renderBusy = guard == 0; g_shellCallDepth = guard == 1; g_paintBatchDepth = guard == 2;
            SendMessageW(g_list, WM_SETREDRAW, FALSE, 0);
            SendMessageW(g_list, WM_SETREDRAW, TRUE, 0);
            Require(g_itemLayoutReusable && !g_framePosted, "a guarded shell transaction scheduled another recovery");
        }
        g_renderBusy = false; g_shellCallDepth = g_paintBatchDepth = 0;
        SendMessageW(g_list, WM_SETREDRAW, FALSE, 0);
        Require(!g_itemLayoutReusable && g_framePosted, "Explorer's refresh start did not schedule recovery without a redraw-enable message");
        SendMessageW(g_list, WM_SETREDRAW, TRUE, 0);
        Require(!g_itemLayoutReusable && g_framePosted, "Explorer's redraw restart did not invalidate the old layout or schedule composition");
        bool recovery = false;
        ULONGLONG deadline = GetTickCount64() + 700;
        while (!recovery && GetTickCount64() < deadline)
        {
            MSG message = {};
            if (PeekMessageW(&message, g_list, WM_TIMER, WM_TIMER, PM_REMOVE))
            {
                recovery = message.wParam == PositionsTimer;
                DispatchMessageW(&message);
            }
            else Sleep(5);
        }
        Require(recovery, "Explorer's refresh did not schedule viewport position recovery");
        KillTimer(g_list, FlushFrameTimer); g_framePosted = false;
    }
    int redrawToggles;
    LRESULT CALLBACK CountRedrawToggles(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == WM_SETREDRAW) redrawToggles++;
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    void ReadBatchDoesNotRepaint()
    {
        Reset(); LONG_PTR style = GetWindowLongPtrW(g_list, GWL_STYLE);
        SetWindowLongPtrW(g_list, GWL_STYLE, style | WS_VISIBLE);
        redrawToggles = 0; SetWindowSubclass(g_list, CountRedrawToggles, 0x4242, 0);
        g_itemLayoutReusable = true;
        for (int read = 0; read < 80; read++) { Require(StartPaintBatch(), "read batch failed"); EndPaintBatch(); }
        Require(redrawToggles == 0, "shell reads changed Explorer's visibility/redraw state");
        Require(!g_framePosted && g_itemLayoutReusable, "unchanged reads queued full repaint or discarded geometry");
        Require(StartPaintBatch(true), "position batch failed"); EndPaintBatch();
        Require(g_framePosted && !g_itemLayoutReusable, "a position transaction failed to request its changed frame");
        RemoveWindowSubclass(g_list, CountRedrawToggles, 0x4242);
        SetWindowLongPtrW(g_list, GWL_STYLE, style);
    }
    void BackdropPreservesColors()
    {
        Reset(); Surface source; RECT rect = ItemRect(0);
        Require(g_icons.Begin(g_list, source.Image.Dc, [](int) { return false; }, [](int) { return std::string("glyph"); }, false, false, false), "glyph capture failed");
        auto over = [](DWORD top, DWORD bottom)
        {
            DWORD inverse = 255 - (top >> 24);
            auto c = [&](int shift) { return min(255U, ((top >> shift) & 255) + (((bottom >> shift) & 255) * inverse + 127) / 255); };
            return (c(24) << 24) | (c(16) << 16) | (c(8) << 8) | c(0);
        };
        size_t offset = static_cast<size_t>(rect.top + 5) * 600 + rect.left + 5;
        for (DWORD alpha : {0U, 1U, 64U, 128U, 192U, 254U, 255U}) for (BYTE opacity : {BYTE(0), BYTE(64), BYTE(128), BYTE(255)})
        {
            DWORD icon = (alpha << 24) | ((180 * alpha / 255) << 16) | ((92 * alpha / 255) << 8) | (240 * alpha / 255);
            source.Image.Pixels[offset] = icon; g_icons.Capture(source.Image.Dc);
            auto scale = [&](int shift) { return ((icon >> shift) & 255) * opacity / 255; };
            DWORD shown = (scale(24) << 24) | (scale(16) << 16) | (scale(8) << 8) | scale(0);
            for (DWORD background : {0x40201008U, 0xC0182430U, 0xFF305010U}) for (DWORD wallpaper : {0xFF000000U, 0xFFCCDDEEU})
            {
                ArgbSurface image(600, 300); image.Clear(); image.Pixels[offset] = background;
                g_icons.PreserveIcons(image, opacity);
                DWORD actual = over(image.Pixels[offset], over(shown, wallpaper));
                DWORD expected = over(shown, over(background, wallpaper));
                for (int shift : {0, 8, 16, 24})
                    Require(std::abs(static_cast<int>((actual >> shift) & 255) - static_cast<int>((expected >> shift) & 255)) <= 2,
                        "independent background tinted a glyph or translucent edge");
            }
        }
    }
    void CaptureOnlyPaintedItem()
    {
        Reset(); ExtraItems extra(1);
        POINT next = {220, 100}; SendMessageW(g_list, LVM_SETITEMPOSITION32, 1, reinterpret_cast<LPARAM>(&next));
        Surface source; RECT first = ItemRect(0), second = ItemRect(1);
        IconSurface captured;
        Require(captured.Begin(g_list, source.Image.Dc, [](int) { return false; }, [](int index) { return std::to_string(index); }, false, false, false), "capture layout failed");
        source.Mark(first); source.Mark(second); captured.Capture(source.Image.Dc);
        size_t firstPixel = static_cast<size_t>(first.top + 5) * 600 + first.left + 5;
        size_t secondPixel = static_cast<size_t>(second.top + 5) * 600 + second.left + 5;
        ArgbSurface initial(600, 300); initial.Clear(); captured.BlendIcons(initial.Dc); GdiFlush();
        Require(initial.Pixels[secondPixel] == Marker, "the initial second glyph was not captured");
        source.Image.Pixels[secondPixel] = 0xFFFF0000;
        source.Image.Pixels[firstPixel] = 0xFF204080;
        captured.CaptureItem(0, source.Image.Dc); captured.FinishCapture();
        ArgbSurface retained(600, 300); retained.Clear(); captured.BlendIcons(retained.Dc); GdiFlush();
        Require(retained.Pixels[firstPixel] == 0xFF204080, "the actually repainted icon was not captured");
        Require(retained.Pixels[secondPixel] == Marker, "a single-item paint recaptured unrelated pixels from the full target");
    }
    void ObservedItemReplacesOldPixels()
    {
        Reset(); Surface source; RECT item = ItemRect(0); source.Mark(item);
        Require(PrepareIconSurface(source.Image.Dc, false), "the unchanged layout was not prepared");
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        Frame(source);
        for (int pass = 0; pass < 12; pass++)
        {
            Stage(source.Image.Dc, CDDS_PREPAINT);
            Require(g_capturing && !g_buffering, "the ordinary Explorer paint path was not exercised");
            Stage(source.Image.Dc, CDDS_ITEMPREPAINT);
            GdiFlush();
            // A changed glyph/shorter label does not cover all pixels of the previous item.
            int x = item.left + (pass % 2 ? 4 : 20), y = item.top + 5;
            source.Image.Pixels[y * 600 + x] = 0xFF804020;
            Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT);
            Stage(source.Image.Dc, CDDS_POSTPAINT);
            ArgbSurface retained(600, 300); retained.Clear(); g_icons.BlendIcons(retained.Dc); GdiFlush();
            int oldX = item.left + (pass % 2 ? 20 : 4);
            Require(source.At(oldX, y) == 0, "ordinary item paint left the previous glyph on Explorer's target");
            Require(retained.Pixels[y * 600 + oldX] == 0, "ordinary item paint cached an old glyph/label beside the new one");
            Require(retained.Pixels[y * 600 + x] == 0xFF804020, "replacement glyph was not captured");
        }
        Require(g_iconUploads == 0 && !g_framePosted && !g_framePending, "item refresh caused full-desktop uploads or a repaint loop");
        g_needsWakePaint = true; g_state.PresentationOpacity = 128; Frame(source);
        g_needsWakePaint = true; g_state.PresentationOpacity = 0; Frame(source);
        g_needsWakePaint = true; g_state.PresentationOpacity = 255; Frame(source);
        Require(source.At(item.left + 20, item.top + 5) == 0, "OLED wake restored a stale glyph");
        Require(source.At(item.left + 4, item.top + 5) == 0xFF804020, "OLED wake lost the final replacement");
        g_backdrop.Reset();
    }
    void ObservedClippedItemPreservesNeighbors()
    {
        Reset(); ExtraItems extra(1);
        POINT next = {220, 100}; SendMessageW(g_list, LVM_SETITEMPOSITION32, 1, reinterpret_cast<LPARAM>(&next));
        g_icons.Reset(); g_itemLayoutReusable = false; // Insertion/positioning can synchronously paint the private list.
        Surface source; RECT first = ItemRect(0), second = ItemRect(1); source.Mark(first); source.Mark(second);
        Frame(source);
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        ArgbSurface initial(600, 300); initial.Clear(); g_icons.BlendIcons(initial.Dc); GdiFlush();
        Require(initial.Pixels[(first.top + 5) * 600 + first.left + 10] == Marker, "initial clipped test glyph was not cached");
        HRGN a = CreateRectRgn(first.left, first.top, first.left + 8, first.bottom);
        HRGN b = CreateRectRgn(first.left + 12, first.top, first.right, first.bottom);
        CombineRgn(a, a, b, RGN_OR); SelectClipRgn(source.Image.Dc, a);
        Stage(source.Image.Dc, CDDS_PREPAINT);
        Require(g_capturing && !g_buffering, "the disjoint refresh did not exercise ordinary Explorer item drawing");
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT); // Explorer replaces this clipped item with transparency.
        Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT);
        Stage(source.Image.Dc, CDDS_POSTPAINT);
        SelectClipRgn(source.Image.Dc, nullptr);
        Require(source.At(first.left + 10, first.top + 5) == Marker, "the source gap in a disjoint paint region was erased");
        ArgbSurface retained(600, 300); retained.Clear(); g_icons.BlendIcons(retained.Dc); GdiFlush();
        Require(retained.Pixels[(first.top + 5) * 600 + first.left + 5] == 0, "clipped replacement retained old glyph pixels");
        Require(retained.Pixels[(first.top + 5) * 600 + first.left + 10] == Marker, "the gap in a disjoint paint region was erased");
        Require(retained.Pixels[(second.top + 5) * 600 + second.left + 5] == Marker, "an unpainted neighboring icon changed");
        DeleteObject(a); DeleteObject(b); g_backdrop.Reset();
    }
    void ObservedItemKeepsOverlappingNeighbour()
    {
        Reset(); ExtraItems extra(1);
        RECT first = ItemRect(0);
        // The second icon overlaps the right half of the first, as icons do when grid alignment is off.
        POINT overlap = {first.left + (first.right - first.left) / 2, first.top};
        SendMessageW(g_list, LVM_SETITEMPOSITION32, 1, reinterpret_cast<LPARAM>(&overlap));
        g_icons.Reset(); g_itemLayoutReusable = false;
        Surface source; first = ItemRect(0); RECT second = ItemRect(1);
        Require(second.left < first.right && second.top < first.bottom, "the test icons do not overlap");
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        Frame(source);
        Stage(source.Image.Dc, CDDS_PREPAINT);
        Require(g_capturing && !g_buffering, "the ordinary Explorer paint path was not exercised");
        GdiFlush();
        source.Image.Pixels[(first.top + 5) * 600 + first.left + 2] = Marker; // a stale pixel of the first icon
        // The second icon is drawn first and paints into the shared part; the first icon, drawn after it, must not
        // clear what its neighbour just drew there.
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 1);
        GdiFlush();
        int x = second.left + 2, y = second.top + 5;
        source.Image.Pixels[y * 600 + x] = 0xFF30A050;
        Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT, 1);
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 0);
        GdiFlush();
        Require(source.At(x, y) == 0xFF30A050, "drawing an icon erased a neighbour drawn earlier in the same paint");
        Require(source.At(first.left + 2, first.top + 5) == 0, "the part of the icon no neighbour drew was not cleared");
        Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT, 0);
        Stage(source.Image.Dc, CDDS_POSTPAINT);
        g_backdrop.Reset();
    }
    void StackedIconsAreClearedOnceAndKeepNoLists()
    {
        Reset(); ExtraItems extra(81);
        RECT first = ItemRect(0);
        // Overflow icons on a full desktop share one cell. Each of these 81 icons overlaps all the others, and item 81
        // overlaps the right half of the stack.
        POINT cell = {first.left, first.top};
        for (int i = 1; i <= 80; i++) SendMessageW(g_list, LVM_SETITEMPOSITION32, i, reinterpret_cast<LPARAM>(&cell));
        POINT beside = {first.left + (first.right - first.left) / 2, first.top};
        SendMessageW(g_list, LVM_SETITEMPOSITION32, 81, reinterpret_cast<LPARAM>(&beside));
        g_icons.Reset(); g_itemLayoutReusable = false;
        Surface source; first = ItemRect(0); RECT side = ItemRect(81);
        Require(side.left < first.right && side.left > first.left, "the side icon does not overlap half of the stack");
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, [](ArgbSurface& image) { PaintFences(image.Dc); }), "backdrop failed");
        Frame(source);
        for (int i = 0; i <= 81; i++)
        {
            Require(g_icons.InStack(i), "an icon in the stack was not recognised as stacked");
            Require(g_icons.ListedNeighbours(i) == 0, "a stacked icon kept a neighbour list");
        }
        Stage(source.Image.Dc, CDDS_PREPAINT);
        Require(g_capturing && !g_buffering, "the ordinary Explorer paint path was not exercised");
        GdiFlush();
        int staleX = first.left + 2, staleY = first.top + 5;
        source.Image.Pixels[staleY * 600 + staleX] = Marker; // an old pixel of the stack, such as a former selection
        // The side icon is drawn first and paints into the part it shares with the stack.
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 81);
        GdiFlush();
        int sideX = side.left + 2, sideY = side.top + 5;
        source.Image.Pixels[sideY * 600 + sideX] = 0xFF30A050;
        Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT, 81);
        // The first icon of the stack clears the cell except what the side icon drew, then draws itself.
        Stage(source.Image.Dc, CDDS_ITEMPREPAINT, 0);
        GdiFlush();
        Require(source.At(staleX, staleY) == 0, "the first icon of a stack left old pixels in its cell");
        Require(source.At(sideX, sideY) == 0xFF30A050, "the first icon of a stack erased a neighbour drawn before it");
        int ownX = first.left + 4, ownY = first.top + 8;
        source.Image.Pixels[ownY * 600 + ownX] = 0xFF804020;
        Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT, 0);
        for (int i = 1; i <= 80; i++) { Stage(source.Image.Dc, CDDS_ITEMPREPAINT, i); Stage(source.Image.Dc, CDDS_ITEMPOSTPAINT, i); }
        Stage(source.Image.Dc, CDDS_POSTPAINT);
        Require(source.At(ownX, ownY) == 0xFF804020, "a later icon of the stack cleared the pixels of the icons below it");
        Require(source.At(sideX, sideY) == 0xFF30A050, "a later icon of the stack erased the neighbour");
        g_backdrop.Reset();
    }
    void PreviewWaitsForCompletedPaint()
    {
        for (bool commit : {false, true})
        {
            Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
            BeginDrag(DragMode::Move, 0, 0, {100, 40}, false); UpdateDrag({190, 65});
            Require(IsWindowVisible(g_ghost), "moving preview was not visible");
            g_paintBatchDepth = 1; // Deliberately hold the replacement frame past release.
            EndDrag(commit);
            Require(g_previewRetiring && IsWindowVisible(g_ghost), "release hid the preview before replacement pixels existed");
            if (commit)
            {
                // Real Explorer keeps its asynchronous positioning transaction suppressed beyond 250 ms on some
                // drops. Pump the real timers while holding that transaction, then complete the frame below.
                ULONGLONG deadline = GetTickCount64() + 350;
                while (GetTickCount64() < deadline)
                {
                    MSG message = {};
                    if (PeekMessageW(&message, g_list, WM_TIMER, WM_TIMER, PM_REMOVE)) DispatchMessageW(&message);
                    else Sleep(5);
                }
                Require(g_previewRetiring && IsWindowVisible(g_ghost), "the preview timed out before a normal delayed shell paint completed");
            }
            CompletePreviewTransition();
            Require(IsWindowVisible(g_ghost), "a queued frame retired the preview too early");
            g_framePosted = false; KillTimer(g_list, FlushFrameTimer);
            g_paintBatchDepth = 0;
            Stage(surface.Image.Dc, CDDS_PREPAINT);
            Require(IsWindowVisible(g_ghost), "paint preparation exposed an incomplete target");
            g_framePosted = true; // A follow-up invalidation must not invalidate this completed handoff.
            Stage(surface.Image.Dc, CDDS_POSTPAINT);
            Require(!g_previewRetiring && !IsWindowVisible(g_ghost) && g_previewRetired == 1 && g_previewRetireTimeouts == 0,
                "a queued follow-up invalidation prevented the completed frame taking over exactly once");
            Frame(surface); Require(g_previewRetired == 1, "later paints repeated the visibility handoff");
        }
        Reset();
        BeginDrag(DragMode::Move, 0, 0, {100, 40}, false); UpdateDrag({190, 65}); g_paintBatchDepth = 1; EndDrag(true);
        ListProc(g_list, WM_TIMER, PreviewRetireTimer, 0, SubclassId, 0);
        Require(!g_previewRetiring && !IsWindowVisible(g_ghost) && g_previewRetireTimeouts == 1,
            "a failed replacement paint left a stale top-level preview behind");
    }
    void TransitionMarksOneCompleteRange()
    {
        Reset(); ExtraItems extra(30);
        redrawRequests = 0;
        SetWindowSubclass(g_list, CountRedraws, 0x4241, 0);
        PaintTransitionFrame();
        Require(redrawRequests == 1, "a transition failed to dirty its items once or requested a redraw per icon");
        g_paintBatchDepth = 1; PaintTransitionFrame(); g_paintBatchDepth = 0;
        Require(redrawRequests == 1, "an unfinished positioning batch painted its partial target");
        RemoveWindowSubclass(g_list, CountRedraws, 0x4241);
    }
    int ownerPaints;
    bool ownerRepaintQueuedFrame;
    LRESULT CALLBACK CountOwnerPaints(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == WM_PAINT)
        {
            ownerPaints++;
            SendMessageW(g_list, WM_SETREDRAW, FALSE, 0);
            SendMessageW(g_list, WM_SETREDRAW, TRUE, 0);
            ownerRepaintQueuedFrame |= g_framePosted;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    void TransitionInvalidatesCompositingOwner()
    {
        Reset();
        HWND owner = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"STATIC", L"Private compositing owner",
            WS_POPUP | WS_VISIBLE, -32000, -32000, 32, 32, nullptr, nullptr, g_instance, nullptr);
        Require(owner != nullptr, "private compositing owner failed");
        HWND previous = g_defView; g_defView = owner;
        struct RestoreOwner { HWND Previous; ~RestoreOwner() { DestroyWindow(g_defView); g_defView = Previous; } } restore{previous};
        SetWindowSubclass(owner, CountOwnerPaints, 0x4242, 0);
        ValidateRect(owner, nullptr); ownerPaints = 0; ownerRepaintQueuedFrame = false;
        PaintTransitionFrame();
        Require(ownerPaints > 0, "the transition did not repaint Explorer's compositing owner");
        int completed = ownerPaints;
        g_paintBatchDepth = 1; PaintTransitionFrame(); g_paintBatchDepth = 0;
        Require(ownerPaints == completed, "an unfinished position transaction repainted the owner");
        g_previewRetiring = true; g_framePosted = true;
        ListProc(g_list, FlushFrameMessage(), g_token, 0, SubclassId, 0);
        g_previewRetiring = false;
        Require(ownerPaints > completed, "the deferred preview handoff did not repaint the compositing owner");
        Require(!ownerRepaintQueuedFrame, "a repaint's internal redraw toggle queued a recovery and suppressed its own frame");
    }
    void StationaryTitleClickDoesNotPaint()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        ValidateRect(g_list, nullptr);
        BeginDrag(DragMode::Move, 0, 0, {100, 40}, false);
        Require(g_iconUploads == 0, "pressing the title replaced an already current icon target");
        EndDrag(true);
        Require(!g_needsWakePaint, "a stationary title click requested icon restoration");
        Require(!g_framePosted, "a stationary title click queued a replacement frame");
        Require(!g_previewRetiring && g_iconUploads == 0, "a stationary title click replaced the icon target");
        Require(!GetUpdateRect(g_list, nullptr, FALSE), "a stationary title click invalidated the desktop");
    }
    std::vector<ShellEvent> contextEvents;
    LRESULT CALLBACK ReceiveContextEvent(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == WM_COPYDATA)
        {
            auto data = reinterpret_cast<COPYDATASTRUCT*>(lParam);
            if (data->cbData >= sizeof(ShellEvent)) contextEvents.push_back(*static_cast<const ShellEvent*>(data->lpData));
            return 1;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    void FenceBodyContextMenu()
    {
        Reset(); contextEvents.clear();
        HWND receiver = CreateWindowExW(0, L"STATIC", L"Context test receiver", 0, 0, 0, 0, 0, nullptr, nullptr, g_instance, nullptr);
        Require(receiver != nullptr, "context receiver failed");
        SetWindowSubclass(receiver, ReceiveContextEvent, 0x4244, 0);
        auto previousWindow = g_controllerWindow; auto previousPid = g_controllerPid;
        g_controllerWindow = receiver; g_controllerPid = GetCurrentProcessId();
        struct Cleanup { HWND Window; HWND Previous; DWORD Pid; ~Cleanup() { DestroyWindow(Window); g_controllerWindow = Previous; g_controllerPid = Pid; } } cleanup{receiver, previousWindow, previousPid};
        POINT blank = {420, 250};
        Require(ContextFenceAt(blank) == 0, "empty body space did not belong to its fence");
        ListProc(g_list, WM_RBUTTONDOWN, 0, MAKELPARAM(blank.x, blank.y), SubclassId, 0);
        ListProc(g_list, WM_RBUTTONUP, 0, MAKELPARAM(blank.x, blank.y), SubclassId, 0);
        Require(contextEvents.size() == 1 && contextEvents.back().Kind == static_cast<int>(EventKind::HeaderMenu) && contextEvents.back().Fence == 0,
            "a body right-click failed to open exactly one fence menu");
        POINT screen = ToScreen(blank);
        Require(contextEvents.back().ScreenX == screen.x && contextEvents.back().ScreenY == screen.y, "menu point was not converted to screen pixels");
        ListProc(g_list, WM_CONTEXTMENU, 0, MAKELPARAM(screen.x, screen.y), SubclassId, 0);
        Require(contextEvents.size() == 2, "a direct context request was swallowed");
        RECT icon = {LVIR_ICON, 0, 0, 0}; SendMessageW(g_list, LVM_GETITEMRECT, 0, reinterpret_cast<LPARAM>(&icon));
        POINT onIcon = {(icon.left + icon.right) / 2, (icon.top + icon.bottom) / 2};
        Require(ItemAt(onIcon) && ContextFenceAt(onIcon) == -1, "an icon lost its Explorer context menu");
        Require(ContextFenceAt({550, 275}) == -1, "loose desktop space was intercepted");
        g_state.Fences[0].RolledUp = 1;
        Require(ContextFenceAt(blank) == -1 && ContextFenceAt({100, 40}) == 0, "rolled body or title context is wrong");
        g_state.HiddenAll = 1; Require(ContextFenceAt({100, 40}) == -1, "hidden fence intercepted a click");
        g_state.HiddenAll = 0; g_state.Fences[0].RolledUp = 0;
        g_state.Count = 2; g_state.Fences[1] = g_state.Fences[0]; g_state.Fences[1].Top = 20;
        Require(ContextFenceAt({420, 60}) == 1, "a covered lower header received the foreground fence's context menu");
    }
    void FrameCellMargins()
    {
        Reset(); g_state.AlignToGrid = 0; g_state.CellWidth = 76; g_state.CellHeight = 85; g_state.Padding = 6; g_state.HeaderHeight = 32;
        RECT area = {0, 0, 3440, 1392};
        g_state.Fences[0].ItemCount = 37;
        RECT apps = FitViewportSize(g_state, g_state.Fences[0], RECT{0, 0, 582, 557}, area);
        RECT expected = {0, 0, 544, 548};
        Require(EqualRect(&apps, &expected), "native free frame fitting differs from managed cell margins");
        RECT again = FitViewportSize(g_state, g_state.Fences[0], apps, area);
        Require(EqualRect(&again, &apps), "native frame fitting is not stable");
        RECT scrolling = FitViewportSize(g_state, g_state.Fences[0], RECT{2960, 1178, 3440, 1392}, area);
        Require(scrolling.right == 3440 && scrolling.bottom == 1392 &&
            (scrolling.right - scrolling.left - 24) % 76 == 0 && (scrolling.bottom - scrolling.top - 38) % 85 == 0,
            "scrolling frame lost its gutter, full cells or anchored edges");
    }
    void PreviewMotionDoesNotRepaintDesktop()
    {
        Reset(); Surface surface; surface.Mark(ItemRect(0)); Frame(surface);
        BeginDrag(DragMode::Move, 0, 0, {100, 40}, false);
        ShowGhost(g_dragOriginal); ValidateRect(g_list, nullptr);
        int uploads = g_iconUploads, backgrounds = g_backdrop.Updates;
        for (int step = 1; step <= 120; step++)
        {
            RECT rect = g_dragOriginal; OffsetRect(&rect, step, step / 2); ShowGhost(rect);
            RECT actual = {}; GetWindowRect(g_ghost, &actual);
            POINT expected = ToScreen({rect.left, rect.top});
            Require(actual.left == expected.x && actual.top == expected.y && g_previewError == 0,
                "position-only layered animation did not reach the requested pixel");
        }
        Require(!GetUpdateRect(g_list, nullptr, FALSE) && uploads == g_iconUploads && backgrounds == g_backdrop.Updates,
            "moving the retained preview invalidated or repainted the desktop");
        DestroyGhost();
    }
    void PublicationIdentityDoesNotChangePresentation()
    {
        Reset(); auto original = std::make_unique<SharedState>(g_state);
        auto next = std::make_unique<SharedState>(*original);
        auto expected = PresentationStamp(*original);
        next->Sequence++; next->ControllerProcessId++; next->ControllerWindow++;
        next->Fences[1].Left++; next->Owners[0].Order++;
        Require(PresentationStamp(*next) == expected, "nonvisual publication metadata or unused entries forced a repaint");
        next->Fences[0].Left++;
        Require(PresentationStamp(*next) != expected, "a changed fence rectangle was ignored");
        *next = *original; next->PresentationOpacity = 128;
        Require(PresentationStamp(*next) != expected, "an OLED opacity change was ignored");
        *next = *original; next->OwnerCount = 1; next->Owners[0] = {42, 0, 0};
        auto owned = PresentationStamp(*next); next->Owners[0].Fence = 1;
        Require(PresentationStamp(*next) != owned, "changed icon ownership was ignored");
    }
    int backdropPositions = 0;
    LRESULT CALLBACK CountBackdropPositions(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam, UINT_PTR, DWORD_PTR)
    {
        if (message == WM_WINDOWPOSCHANGED) backdropPositions++;
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    void BackdropPixelsDoNotRepositionWindows()
    {
        Reset();
        auto paint = [](ArgbSurface& image) { FillArgb(image.Dc, RECT{10, 10, 100, 100}, 0x80102030); };
        Require(g_backdrop.Update(g_list, g_defView, g_instance, 1, paint), "initial backdrop failed");
        backdropPositions = 0;
        SetWindowSubclass(g_backdrop.Window(), CountBackdropPositions, 0x4243, 0);
        for (int stamp = 2; stamp <= 20; stamp++)
            Require(g_backdrop.Update(g_list, g_defView, g_instance, stamp, paint), "pixel update failed");
        Require(g_backdrop.Updates == 20 && backdropPositions == 0,
            "a pixel-only background change showed, reordered or moved desktop children");
        RemoveWindowSubclass(g_backdrop.Window(), CountBackdropPositions, 0x4243);
    }
    void ViewportScrollbar()
    {
        Reset(); auto& fence = g_state.Fences[0];
        fence.Columns = 3; fence.VisibleRows = 2; fence.ItemCount = 30; fence.ScrollRow = 0;
        RECT first = ScrollThumb(fence, 32), track = ScrollTrack(fence, 32);
        Require(ScrollbarAt({track.left + 2, track.top + 2}) == 0, "visible scrollbar is not interactive");
        Require(ScrollRowAt(fence, 32, track.top - 100, 0) == 0, "thumb escaped the top");
        Require(ScrollRowAt(fence, 32, track.bottom + 100, 0) == 8, "thumb cannot reach the last row");
        fence.ScrollRow = 8; RECT last = ScrollThumb(fence, 32);
        Require(first.top == track.top && last.bottom == track.bottom, "scrollbar endpoints do not match the viewport");
        fence.RolledUp = 1;
        Require(ScrollbarAt({track.left + 2, track.top + 2}) == -1, "a rolled fence exposes its scrollbar");
    }
    // Registered message numbers are zero in this executable, because DllMain does not run; a test that needs one
    // registers it and restores zero afterwards.
    struct RegisteredMessages
    {
        UINT State = g_stateMessage, Detach = g_detachMessage;
        RegisteredMessages() { g_stateMessage = RegisterWindowMessageW(StateChangedMessage); g_detachMessage = RegisterWindowMessageW(DetachMessage); }
        ~RegisteredMessages() { g_stateMessage = State; g_detachMessage = Detach; }
    };
    void DetachWaitsForShellCalls()
    {
        Reset(); RegisteredMessages messages;
        g_detachPending = false;
        {
            ShellCall call;
            ListProc(g_list, g_detachMessage, g_token, 0, SubclassId, 0);
            Require(g_detachPending, "a detach inside a pumping shell call ran at once");
            ListProc(g_list, WM_TIMER, DetachTimer, 0, SubclassId, 0);
            Require(g_detachPending, "the detach timer ran while the shell call was still active");
        }
        g_detachPending = false; g_renderBusy = true;
        ListProc(g_list, g_detachMessage, g_token, 0, SubclassId, 0);
        Require(g_detachPending, "a detach during icon surface preparation ran at once");
        g_renderBusy = false;
        ListProc(g_list, WM_TIMER, DetachTimer, 0, SubclassId, 0);
        Require(!g_detachPending, "the deferred detach did not run once the paint had finished");
        ListProc(g_list, g_detachMessage, g_token, 0, SubclassId, 0);
        Require(!g_detachPending, "an idle detach was deferred");
        KillTimer(g_list, DetachTimer);
    }
    void DelayedNoticeIsResent()
    {
        Reset(); RegisteredMessages messages; contextEvents.clear();
        auto previousWindow = g_controllerWindow; auto previousPid = g_controllerPid; auto previousSequence = g_state.Sequence;
        g_controllerWindow = nullptr; g_state.Sequence = 41;
        Notify(EventKind::FenceRectChanged, 0, RECT{10, 20, 110, 120});
        Require(g_notices.size() == 1, "an undelivered fence move was dropped");
        Notify(EventKind::FenceRectChanged, 0, RECT{30, 40, 130, 140});
        Require(g_notices.size() == 1 && g_notices[0].Rect.left == 30, "a newer move of the same fence did not replace the older one");
        g_stateDeferred = false;
        ListProc(g_list, g_stateMessage, g_token, 0, SubclassId, 0);
        Require(g_stateDeferred, "a publication was applied while a fence move had not reached the controller");
        HWND receiver = CreateWindowExW(0, L"STATIC", L"Notice test receiver", 0, 0, 0, 0, 0, nullptr, nullptr, g_instance, nullptr);
        Require(receiver != nullptr, "notice receiver failed");
        SetWindowSubclass(receiver, ReceiveContextEvent, 0x4245, 0);
        g_controllerWindow = receiver;
        g_controllerPid = GetCurrentProcessId();
        g_state.Sequence = 42;
        RetryNotices();
        Require(contextEvents.size() == 1 && contextEvents[0].Kind == static_cast<int>(EventKind::FenceRectChanged) && contextEvents[0].Left == 30,
            "the delayed fence move was not delivered once");
        Require(contextEvents[0].ScreenX == 41, "the delayed move lost the publication its fence index refers to");
        Require(g_notices.empty() && !g_stateDeferred, "the held publication was not released after delivery");
        DestroyWindow(receiver);
        g_controllerWindow = nullptr;
        Notify(EventKind::ScrollChanged, 0, RECT{2, 0, 0, 0});
        int serial = g_notices.empty() ? 0 : g_notices[0].Serial;
        RetryNotices();
        Require(g_notices.size() == 1, "a notice was given up before its five seconds");
        Require(serial != 0 && g_notices[0].Serial == serial, "a retry changed the report's number, so the controller could not drop a duplicate");
        g_notices[0].Since -= NoticeLifetime;
        RetryNotices();
        Require(g_notices.empty(), "an unresponsive controller kept a notice pending forever");
        // Fill the queue with one report per kind and fence; a further report must push out a scroll, never a move.
        g_notices.clear();
        for (int fence = 0; fence < MaxFences; fence++) Notify(EventKind::ScrollChanged, fence, RECT{fence, 0, 0, 0});
        for (int fence = 0; fence < MaxFences; fence++) Notify(EventKind::FenceRectChanged, fence, RECT{fence, 0, 0, 0});
        Require(g_notices.size() == MaxNotices, "the queue did not hold one report per kind and fence");
        Notify(EventKind::FenceRectChanged, MaxFences, RECT{999, 0, 0, 0});
        auto moves = std::count_if(g_notices.begin(), g_notices.end(), [](const Notice& notice) { return notice.Kind == EventKind::FenceRectChanged; });
        Require(g_notices.size() == MaxNotices && g_notices.back().Rect.left == 999 && moves == MaxFences + 1, "a full queue dropped a fence move instead of a scroll");
        g_notices.clear();
        KillTimer(g_list, NoticeTimer); g_stateDeferred = false;
        g_controllerWindow = previousWindow; g_controllerPid = previousPid; g_state.Sequence = previousSequence;
    }
    void ParkedSelectionIsNotDragged()
    {
        Reset();
        LVITEMW item = {}; wchar_t title[] = L"Parked icon"; item.mask = LVIF_TEXT; item.pszText = title; item.iItem = 1;
        int parked = static_cast<int>(SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item)));
        Require(parked > 0, "second test item failed");
        POINT visible = {100, 100}, offscreen = {-30000, 85};
        SendMessageW(g_list, LVM_SETITEMPOSITION32, 0, reinterpret_cast<LPARAM>(&visible));
        SendMessageW(g_list, LVM_SETITEMPOSITION32, parked, reinterpret_cast<LPARAM>(&offscreen));
        LVITEMW select = {}; select.stateMask = LVIS_SELECTED; select.state = LVIS_SELECTED;
        SendMessageW(g_list, LVM_SETITEMSTATE, static_cast<WPARAM>(-1), reinterpret_cast<LPARAM>(&select));
        std::vector<POINT> positions;
        Require(SelectedPositions(positions), "the selection was reported as cut short");
        Require(positions.size() == 1 && positions[0].x == visible.x && positions[0].y == visible.y, "a parked icon of a scrolled fence was reported as dragged");
        select.state = 0;
        SendMessageW(g_list, LVM_SETITEMSTATE, static_cast<WPARAM>(-1), reinterpret_cast<LPARAM>(&select));
        SendMessageW(g_list, LVM_DELETEITEM, parked, 0);
    }
    void FreeCellsSkipOccupiedIcons()
    {
        // Four cells per row at x = 22, 98, 174 and 250. The second icon sits between the last two and covers both.
        RECT area = {0, 0, 4 * 76, 2 * 85 + 2};
        std::vector<POINT> occupied = {{22, 2}, {22 + 2 * 76 + 10, 2}};
        auto cells = FreeCells(occupied, 3, area, 0, 2, 76, 85, 22);
        Require(cells.size() == 3, "not every parked icon got a place");
        Require(cells[0].x == 98 && cells[0].y == 2, "the first free cell was not next to the occupied one");
        Require(cells[1].x == 22 && cells[1].y == 87, "a cell partly covered by an icon was used");
        Require(cells[2].x == 98 && cells[2].y == 87, "the second row was not filled from the left");
        auto full = FreeCells(occupied, 8, RECT{0, 0, 76, 87}, 0, 2, 76, 85, 22);
        Require(full.size() == 8 && std::all_of(full.begin(), full.end(), [](POINT p) { return p.x == 22 && p.y == 2; }),
            "icons on a full desktop stayed off-screen instead of sharing the first cell");
        std::vector<POINT> many;
        for (int i = 0; i < 5000; i++) many.push_back({22 + (i % 40) * 76, 2 + (i / 40) * 85});
        LONGLONG start = Ticks();
        auto spread = FreeCells(many, 5000, RECT{0, 0, 80 * 76, 260 * 85}, 0, 2, 76, 85, 22);
        Require(spread.size() == 5000 && Microseconds(Ticks() - start) < 500000, "placing five thousand icons was not linear");
    }
    void HostileStateIsNormalized()
    {
        auto state = std::make_unique<SharedState>();
        state->Count = 999; state->OwnerCount = -4; state->HeaderHeight = 96; state->FontHeight = 45;
        state->CellWidth = 100000; state->CellHeight = 85; state->AlignToGrid = 1; state->GridOriginX = 1 << 30;
        state->Fences[0] = {}; state->Fences[0].Left = -2000000000; state->Fences[0].Right = -2100000000; state->Fences[0].Bottom = 2000000000;
        NormalizeState(*state);
        Require(state->Count == MaxFences && state->OwnerCount == 0, "fence or owner counts were not bounded");
        Require(state->HeaderHeight == 96 && state->FontHeight == 45, "a 300 percent title bar was clamped below the controller's size");
        Require(state->AlignToGrid == 0 && state->CellWidth == 0 && state->GridOriginX == 0, "an oversized cell kept its values");
        Require(state->Fences[0].Left == -MaxCoordinate && state->Fences[0].Right >= state->Fences[0].Left && state->Fences[0].Bottom == MaxCoordinate,
            "fence coordinates were not bounded");
        state->HeaderHeight = 4000; NormalizeState(*state);
        Require(state->HeaderHeight == MaxHeaderHeight, "an oversized title bar was accepted");
        auto copy = std::make_unique<SharedState>();
        state->Sequence = 0;
        Require(!CopyPublishedState(state.get(), *copy), "a publication being written was taken");
        state->Sequence = 7;
        Require(CopyPublishedState(state.get(), *copy) && copy->Sequence == 7, "a complete publication was refused");
    }
    void QuickHideRecoversWithoutController()
    {
        Reset();
        auto previousWindow = g_controllerWindow;
        g_controllerWindow = nullptr; g_state.HiddenAll = 1; g_state.Count = 0;
        POINT blank = {590, 290};
        Require(!ItemAt(blank), "the test point lies on an icon");
        ListProc(g_list, WM_LBUTTONDBLCLK, 0, MAKELPARAM(blank.x, blank.y), SubclassId, 0);
        Require(g_state.HiddenAll == 0, "hidden icons stayed hidden although the controller did not answer");
        g_controllerWindow = previousWindow; g_state.Count = 1;
    }
    void ResizedIconSurvivesPartialNeighbourPaint()
    {
        Reset();
        LVITEMW second = {}; wchar_t secondTitle[] = L"Neighbour";
        second.mask = LVIF_TEXT | LVIF_IMAGE; second.iItem = 1; second.pszText = secondTitle; second.iImage = 0;
        int neighbour = static_cast<int>(SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&second)));
        Require(neighbour == 1, "neighbour test item failed");
        SendMessageW(g_list, LVM_SETITEMPOSITION, 1, MAKELPARAM(240, 120));
        Surface surface;
        RECT firstRect = ItemRect(0), neighbourRect = ItemRect(1);
        surface.Mark(firstRect);
        surface.Mark(neighbourRect);
        Frame(surface);
        Require(surface.At(firstRect.left + 5, firstRect.top + 5) == Marker, "initial Frame did not retain item 0 marker");
        // Change item 0's label length so its LVIR_BOUNDS changes while the next paint is clipped only to item 1.
        wchar_t longer[] = L"Retained icon with a much longer label";
        LVITEMW rename = {}; rename.mask = LVIF_TEXT; rename.iItem = 0; rename.pszText = longer;
        SendMessageW(g_list, LVM_SETITEMTEXTW, 0, reinterpret_cast<LPARAM>(&rename));
        int saved = SaveDC(surface.Image.Dc);
        IntersectClipRect(surface.Image.Dc, neighbourRect.left, neighbourRect.top, neighbourRect.right, neighbourRect.bottom);
        g_itemLayoutReusable = false;
        Require(PrepareIconSurface(surface.Image.Dc, false), "partial neighbour paint failed to prepare surface");
        RestoreDC(surface.Image.Dc, saved);
        ArgbSurface backdrop(600, 300); backdrop.Clear();
        FillArgb(backdrop.Dc, RECT{0, 0, 600, 300}, 0xC0101218);
        g_icons.PreserveIcons(backdrop, 255);
        GdiFlush();
        DWORD preserved = backdrop.Pixels[static_cast<size_t>(firstRect.top + 5) * 600 + firstRect.left + 5];
        DWORD untouched = backdrop.Pixels[static_cast<size_t>(290) * 600 + 590];
        wchar_t restore[] = L"Retained icon"; rename.pszText = restore;
        SendMessageW(g_list, LVM_SETITEMTEXTW, 0, reinterpret_cast<LPARAM>(&rename));
        SendMessageW(g_list, LVM_DELETEITEM, neighbour, 0);
        Require(preserved != untouched, "resizing an icon during a partial neighbour paint wiped its glyph and dimmed it under the backdrop");
    }
    void AllFourResizeCornersUseDiagonalCursors()
    {
        Require(CursorFor(EdgeLeft | EdgeTop) == IDC_SIZENWSE, "top-left corner did not use NWSE cursor");
        Require(CursorFor(EdgeRight | EdgeBottom) == IDC_SIZENWSE, "bottom-right corner did not use NWSE cursor");
        Require(CursorFor(EdgeRight | EdgeTop) == IDC_SIZENESW, "top-right corner did not use NESW cursor");
        Require(CursorFor(EdgeLeft | EdgeBottom) == IDC_SIZENESW, "bottom-left corner did not use NESW cursor");
        Require(CursorFor(EdgeLeft) == IDC_SIZEWE && CursorFor(EdgeRight) == IDC_SIZEWE, "horizontal edge cursor changed");
        Require(CursorFor(EdgeTop) == IDC_SIZENS && CursorFor(EdgeBottom) == IDC_SIZENS, "vertical edge cursor changed");
    }
    void ProtocolV10RejectsForeignTokens()
    {
        Reset(); RegisteredMessages messages;
        WPARAM wrong = g_token ^ 0x10000ULL;
        g_framePosted = true;
        Require(ListProc(g_list, FlushFrameMessage(), wrong, 0, SubclassId, 0) == 0 && g_framePosted, "FlushFrame accepted a foreign token");
        g_framePosted = false;
        g_detachPending = false;
        {
            ShellCall call;
            Require(ListProc(g_list, g_detachMessage, wrong, 0, SubclassId, 0) == 0 && !g_detachPending, "Detach accepted a foreign token");
        }
        g_stateDeferred = false;
        Notify(EventKind::FenceRectChanged, 0, RECT{10, 20, 110, 120});
        Require(ListProc(g_list, g_stateMessage, wrong, 0, SubclassId, 0) == 0 && !g_stateDeferred, "StateChanged accepted a foreign token");
        g_notices.clear(); KillTimer(g_list, NoticeTimer);
        UINT query = RegisterWindowMessageW(QueryPaintMessage);
        Require(ListProc(g_list, query, wrong, 0, SubclassId, 0) == 0, "QueryPaint accepted a foreign token");
    }
    struct HostedDesktop
    {
        HWND Host = nullptr;
        HWND Worker = nullptr;
        HWND View = nullptr;
        HWND List = nullptr;
        HWND PreviousView = nullptr;
        HWND PreviousList = nullptr;
        bool PreviousAttached = false;
        HIMAGELIST Images = nullptr;
        HostedDesktop()
        {
            PreviousView = g_defView; PreviousList = g_list; PreviousAttached = g_attached;
            Host = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW, L"STATIC", L"Simulated Progman", WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN, 0, 0, 600, 300, nullptr, nullptr, g_instance, nullptr);
            Require(Host != nullptr, "simulated Progman creation failed");
            View = CreateWindowExW(WS_EX_LAYERED, L"STATIC", L"Simulated DefView", WS_CHILD, 0, 0, 600, 300, Host, nullptr, g_instance, nullptr);
            Require(View != nullptr, "simulated DefView creation failed");
            Worker = CreateWindowExW(0, L"STATIC", L"Simulated WorkerW", WS_CHILD, 0, 0, 600, 300, Host, nullptr, g_instance, nullptr);
            Require(Worker != nullptr, "simulated WorkerW creation failed");
            SetWindowPos(Worker, View, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            List = CreateWindowExW(0, WC_LISTVIEWW, L"Simulated FolderView", WS_CHILD | LVS_ICON, 0, 0, 600, 300, View, nullptr, g_instance, nullptr);
            Require(List != nullptr, "simulated FolderView creation failed");
            Images = ImageList_Create(32, 32, ILC_COLOR32, 1, 1);
            ImageList_AddIcon(Images, LoadIconW(nullptr, IDI_INFORMATION));
            SendMessageW(List, LVM_SETIMAGELIST, LVSIL_NORMAL, reinterpret_cast<LPARAM>(Images));
            LVITEMW item = {}; wchar_t title[] = L"Hosted icon"; item.mask = LVIF_TEXT | LVIF_IMAGE; item.pszText = title; item.iImage = 0;
            SendMessageW(List, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item));
            SendMessageW(List, LVM_SETITEMPOSITION, 0, MAKELPARAM(100, 100));
            SetWindowSubclass(View, DefViewProc, SubclassId, 0);
            SetWindowSubclass(List, ListProc, SubclassId, 0);
            g_defView = View; g_list = List; g_attached = true;
            g_backdrop.Reset(); g_icons.Reset();
            g_passthrough = false; g_surfaceDirty = false; g_capturingDragIcons = false; g_capturing = false;
            g_buffering = false; g_replaying = false; g_drawDepth = 0; g_needsWakePaint = false; g_forceFrame = false;
            g_observedFrames = 0; g_iconUploads = 0; g_itemLayoutReusable = false;
        }
        ~HostedDesktop()
        {
            DestroyGhost(); g_drag = DragMode::None; g_dragFence = -1; g_previewActive = false; g_previewRetiring = false;
            g_backdrop.Reset(); g_icons.Reset();
            g_passthrough = false; g_surfaceDirty = false; g_capturingDragIcons = false; g_capturing = false;
            g_buffering = false; g_replaying = false; g_drawDepth = 0;
            if (List) RemoveWindowSubclass(List, ListProc, SubclassId);
            if (View) RemoveWindowSubclass(View, DefViewProc, SubclassId);
            if (Host) DestroyWindow(Host);
            if (Images) ImageList_Destroy(Images);
            g_defView = PreviousView; g_list = PreviousList; g_attached = PreviousAttached;
        }
    };
    void BackdropSitsBehindDefViewAndRecoversZOrder()
    {
        Reset();
        HostedDesktop desktop;
        Require(DesktopBackdrop::CanSitBehindView(desktop.View), "hosted DefView was not recognized as supporting a sibling backdrop");
        // Verify orphaned backdrop windows from prior sessions under DefView or Progman are swept cleanly.
        WNDCLASSEXW staleClass = {sizeof(staleClass)}; staleClass.lpfnWndProc = DefWindowProcW; staleClass.hInstance = g_instance; staleClass.lpszClassName = L"NaxFoldersDesktopBackdrop-999999";
        RegisterClassExW(&staleClass);
        HWND staleViewChild = CreateWindowExW(0, staleClass.lpszClassName, L"", WS_CHILD, 0, 0, 10, 10, desktop.View, nullptr, g_instance, nullptr);
        HWND staleHostChild = CreateWindowExW(0, staleClass.lpszClassName, L"", WS_CHILD, 0, 0, 10, 10, desktop.Host, nullptr, g_instance, nullptr);
        Require(staleViewChild != nullptr && staleHostChild != nullptr, "stale test backdrop creation failed");
        DesktopBackdrop::DestroyStaleWindows(desktop.View);
        Require(!IsWindow(staleViewChild) && !IsWindow(staleHostChild), "DestroyStaleWindows did not remove orphaned backdrop windows");
        Require(UpdateDesktopBackdrop(), "hosted UpdateDesktopBackdrop failed");
        Require(g_backdrop.Ready() && g_backdrop.BehindView() && g_backdrop.UsesDirectComposition(), "backdrop did not enter DirectComposition BehindView mode");
        Require((GetWindowLongPtrW(g_backdrop.Window(), GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0, "DirectComposition backdrop lacked WS_EX_NOREDIRECTIONBITMAP");
        Require(GetParent(g_backdrop.Window()) == desktop.Host, "backdrop was not parented to DefView's host");
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(), "backdrop was not placed directly below DefView");
        Require(GetWindow(g_backdrop.Window(), GW_HWNDNEXT) == desktop.Worker, "backdrop was not placed above the wallpaper WorkerW");
        // Resize list and verify the DirectComposition swap chain resizes cleanly without error.
        SetWindowPos(desktop.List, nullptr, 0, 0, 640, 320, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        Require(UpdateDesktopBackdrop() && g_backdrop.Ready(), "DirectComposition backdrop failed to resize swap chain");
        SetWindowPos(desktop.List, nullptr, 0, 0, 600, 300, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        Require(UpdateDesktopBackdrop() && g_backdrop.Ready(), "DirectComposition backdrop failed to restore swap chain size");
        int initialUpdates = g_backdrop.Updates;
        g_icons.Revision += 10;
        Require(UpdateDesktopBackdrop() && g_backdrop.Updates == initialUpdates, "icon revision changes triggered backdrop redraws in BehindView mode");
        // Verify pixel-only fence updates do not reposition or reorder windows when Z-order is intact.
        backdropPositions = 0;
        SetWindowSubclass(g_backdrop.Window(), CountBackdropPositions, 0x4246, 0);
        g_state.Fences[0].Left += 4;
        Require(UpdateDesktopBackdrop() && g_backdrop.Updates == initialUpdates + 1 && backdropPositions == 0,
            "a pixel-only fence update repositioned the BehindView backdrop");
        RemoveWindowSubclass(g_backdrop.Window(), CountBackdropPositions, 0x4246);
        // 1) If DefView itself changes Z-order (e.g. moved below WorkerW), WM_WINDOWPOSCHANGED re-anchors backdrop directly below DefView.
        SetWindowPos(desktop.View, desktop.Worker, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(), "WM_WINDOWPOSCHANGED failed to keep backdrop directly below DefView");
        // Restore DefView to top, then verify backdrop follows directly below DefView above WorkerW.
        SetWindowPos(desktop.View, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(), "WM_WINDOWPOSCHANGED failed to restore backdrop directly below DefView");
        Require(GetWindow(g_backdrop.Window(), GW_HWNDNEXT) == desktop.Worker, "restored backdrop was not above WorkerW");
        // 2) If WorkerW is inserted directly below DefView without touching DefView, EnsureZOrder/paint restores order.
        SetWindowPos(desktop.Worker, desktop.View, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == desktop.Worker, "test failed to displace backdrop Z-order");
        Require(UpdateDesktopBackdrop(), "UpdateDesktopBackdrop failed during Z-order repair");
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(), "UpdateDesktopBackdrop failed to repair displaced backdrop Z-order");
        Require(GetWindow(g_backdrop.Window(), GW_HWNDNEXT) == desktop.Worker, "repaired backdrop was not above WorkerW");
        // 3) Reparenting DefView to a new top-level host (Win10/11 23H2 WorkerW transition) migrates the backdrop immediately via WM_WINDOWPOSCHANGED,
        // and if WM_WINDOWPOSCHANGED was busy, EnsureZOrder detects the host mismatch and pass-through paint migrates it.
        HWND secondHost = CreateWindowExW(0, L"STATIC", L"Simulated Top WorkerW", WS_POPUP, 0, 0, 600, 300, nullptr, nullptr, g_instance, nullptr);
        Require(secondHost != nullptr, "second simulated host failed");
        g_renderBusy = true;
        SetParent(desktop.View, secondHost);
        g_renderBusy = false;
        Require(!g_backdrop.EnsureZOrder(desktop.View), "EnsureZOrder did not detect DefView reparenting");
        Surface surface;
        Stage(surface.Image.Dc, CDDS_PREPAINT);
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        Require(g_backdrop.Ready() && g_backdrop.BehindView() && GetParent(g_backdrop.Window()) == secondHost,
            "pass-through paint did not migrate backdrop after DefView reparenting");
        Require(GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(), "migrated backdrop was not directly below DefView");
        SetParent(desktop.View, desktop.Host);
        Require(GetParent(g_backdrop.Window()) == desktop.Host && GetWindow(desktop.View, GW_HWNDNEXT) == g_backdrop.Window(),
            "WM_WINDOWPOSCHANGED did not immediately migrate backdrop back to original host");
        DestroyWindow(secondHost);
    }
    void BehindViewNormalPaintsPassThroughWithoutCorruptingSelections()
    {
        Reset();
        HostedDesktop desktop;
        LVITEMW second = {}; wchar_t secondTitle[] = L"Outside icon";
        second.mask = LVIF_TEXT | LVIF_IMAGE; second.iItem = 1; second.pszText = secondTitle; second.iImage = 0;
        Require(SendMessageW(desktop.List, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&second)) == 1, "second hosted item failed");
        SendMessageW(desktop.List, LVM_SETITEMPOSITION, 1, MAKELPARAM(480, 100));
        Require(UpdateDesktopBackdrop(), "hosted backdrop failed");
        Require(PassThroughIconPaints(), "normal BehindView desktop did not enter pure pass-through mode");
        Surface surface;
        RECT item = ItemRect(0), outside = ItemRect(1);
        surface.Mark(item);
        surface.Mark(outside);
        // Simulate Explorer's translucent selection box extending outside LVIR_BOUNDS.
        constexpr DWORD SelectionGlow = 0x50C0C8D0;
        RECT expanded = { max(0L, item.left - 6), max(0L, item.top - 4), min(599L, item.right + 6), min(299L, item.bottom + 8) };
        for (int x = expanded.left; x < expanded.right; x++)
        {
            surface.Image.Pixels[expanded.top * 600 + x] = SelectionGlow;
            surface.Image.Pixels[(expanded.bottom - 1) * 600 + x] = SelectionGlow;
        }
        GdiFlush();
        std::vector<DWORD> expected(surface.Image.Pixels, surface.Image.Pixels + 600 * 300);
        int updatesBefore = g_backdrop.Updates;
        for (int pass = 0; pass < 50; pass++)
        {
            LRESULT flags = Stage(surface.Image.Dc, CDDS_PREPAINT);
            Require((flags & CDRF_NOTIFYITEMDRAW) == 0 && (flags & CDRF_NOTIFYPOSTPAINT) != 0,
                "normal BehindView pass-through requested item draw notifications");
            Stage(surface.Image.Dc, CDDS_POSTPAINT);
        }
        GdiFlush();
        Require(std::equal(expected.begin(), expected.end(), surface.Image.Pixels),
            "normal BehindView paints altered selection highlight or icon pixels");
        Require(g_iconUploads == 0 && g_backdrop.Updates == updatesBefore && g_observedFrames == 50,
            "normal BehindView paints uploaded icons or redrew the backdrop");
        // Roll up fence 0: hidden items are skipped via CDRF_SKIPDEFAULT while visible items stay untouched.
        g_state.Fences[0].RolledUp = 1;
        LRESULT rolledFlags = Stage(surface.Image.Dc, CDDS_PREPAINT);
        Require((rolledFlags & CDRF_NOTIFYITEMDRAW) != 0, "rolled BehindView fence did not request item filtering");
        Require((Stage(surface.Image.Dc, CDDS_ITEMPREPAINT, 0) & CDRF_SKIPDEFAULT) != 0, "rolled BehindView item was not skipped");
        Require((Stage(surface.Image.Dc, CDDS_ITEMPREPAINT, 1) & CDRF_SKIPDEFAULT) == 0, "visible BehindView item outside rolled fence was skipped");
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        GdiFlush();
        Require(surface.At(outside.left + 5, outside.top + 5) == Marker, "visible BehindView item was cleared by BeforeItem");
    }
    void FocusOrSelectionChangeInvalidatesBufferedItemRects()
    {
        Reset();
        g_itemLayoutReusable = true;
        NMLISTVIEW select = {}; select.hdr = {g_list, 1, LVN_ITEMCHANGED}; select.iItem = 0;
        select.uChanged = LVIF_STATE; select.uOldState = 0; select.uNewState = LVIS_SELECTED;
        SendMessageW(g_defView, WM_NOTIFY, 1, reinterpret_cast<LPARAM>(&select));
        Require(!g_itemLayoutReusable, "selection state change kept stale LVIR_BOUNDS reusable");
        g_itemLayoutReusable = true;
        NMLISTVIEW focus = {}; focus.hdr = {g_list, 1, LVN_ITEMCHANGED}; focus.iItem = 0;
        focus.uChanged = LVIF_STATE; focus.uOldState = LVIS_SELECTED; focus.uNewState = LVIS_SELECTED | LVIS_FOCUSED;
        SendMessageW(g_defView, WM_NOTIFY, 1, reinterpret_cast<LPARAM>(&focus));
        Require(!g_itemLayoutReusable, "focus state change kept stale LVIR_BOUNDS reusable");
    }
    void BehindViewDragKeepsStationaryClickSilentAndCapturesOnMove()
    {
        Reset();
        HostedDesktop desktop;
        Require(UpdateDesktopBackdrop(), "hosted backdrop failed");
        ValidateRect(desktop.List, nullptr);
        int updatesBefore = g_backdrop.Updates;
        BeginDrag(DragMode::Move, 0, 0, {100, 40}, false);
        Require(!g_dragIcons && g_iconUploads == 0 && g_backdrop.Updates == updatesBefore,
            "stationary BehindView title press captured icons or repainted");
        EndDrag(true);
        Require(!g_needsWakePaint && !g_framePosted && !GetUpdateRect(desktop.List, nullptr, FALSE),
            "stationary BehindView title click invalidated the desktop");
        // Now perform an actual drag move and verify drag icons capture on first movement and preview retires on pass-through post-paint.
        BeginDrag(DragMode::Move, 0, 0, {100, 40}, false);
        UpdateDrag({140, 60});
        Require(g_dragIcons != nullptr && g_previewActive && IsWindowVisible(g_ghost),
            "first BehindView drag move did not capture icons and show preview");
        RECT item = ItemRect(0);
        int capturedPixels = 0;
        GdiFlush();
        for (int y = max(0L, item.top - g_dragOriginal.top); y < min(static_cast<LONG>(g_dragIcons->Height), item.bottom - g_dragOriginal.top); y++)
            for (int x = max(0L, item.left - g_dragOriginal.left); x < min(static_cast<LONG>(g_dragIcons->Width), item.right - g_dragOriginal.left); x++)
                if (g_dragIcons->Pixels[static_cast<size_t>(y) * g_dragIcons->Width + x] >> 24) capturedPixels++;
        Require(capturedPixels > 0, "BehindView WM_PRINTCLIENT drag capture did not render the fence item into g_dragIcons");
        Require(g_backdrop.Updates > updatesBefore, "starting BehindView drag did not hide the source fence on the backdrop");
        g_paintBatchDepth = 1;
        EndDrag(true);
        Require(g_previewRetiring && IsWindowVisible(g_ghost), "BehindView drop hid preview before replacement paint completed");
        g_paintBatchDepth = 0; g_framePosted = false; KillTimer(desktop.List, FlushFrameTimer);
        Surface surface;
        Stage(surface.Image.Dc, CDDS_PREPAINT);
        Stage(surface.Image.Dc, CDDS_POSTPAINT);
        Require(!g_previewRetiring && !IsWindowVisible(g_ghost) && g_previewRetired == 1,
            "pass-through post-paint did not retire the BehindView drag preview");
        // Verify a nested WM_PAINT during drag capture is not hijacked by g_capturingDragIcons.
        g_capturingDragIcons = true;
        g_dragFence = 0;
        g_state.OwnerCount = 1;
        g_state.Owners[0] = {static_cast<unsigned int>(SendMessageW(desktop.List, LVM_MAPINDEXTOID, 0, 0)), 1, 0};
        UINT savedMessage = g_currentListMessage;
        g_currentListMessage = WM_PAINT;
        Surface nested;
        Stage(nested.Image.Dc, CDDS_PREPAINT);
        Require((Stage(nested.Image.Dc, CDDS_ITEMPREPAINT, 0) & CDRF_SKIPDEFAULT) == 0,
            "nested WM_PAINT was hijacked by g_capturingDragIcons");
        Stage(nested.Image.Dc, CDDS_POSTPAINT);
        g_currentListMessage = WM_PRINTCLIENT;
        Require((Stage(nested.Image.Dc, CDDS_ITEMPREPAINT, 0) & CDRF_SKIPDEFAULT) != 0,
            "WM_PRINTCLIENT drag capture did not filter foreign fence icons");
        g_currentListMessage = savedMessage;
        g_capturingDragIcons = false;
        g_dragFence = -1;
        g_state.OwnerCount = 0;
    }
    void BehindViewOledFadeAndWakeReturnsToPassThrough()
    {
        Reset();
        HostedDesktop desktop;
        Require(UpdateDesktopBackdrop(), "hosted backdrop failed");
        Require(PassThroughIconPaints(), "initial BehindView state was not pass-through");
        Surface surface;
        RECT item = ItemRect(0); surface.Mark(item);
        g_state.PresentationOpacity = 128;
        Frame(surface);
        Require(g_surfaceDirty && !PassThroughIconPaints(), "OLED dim did not mark BehindView surface dirty");
        g_state.PresentationOpacity = 0;
        Frame(surface);
        Require(surface.At(item.left + 5, item.top + 5) == 0, "OLED sleep left static icon pixels in BehindView mode");
        QueueFrame();
        Require(g_framePosted, "test failed to queue a pending fade frame before wake");
        ListProc(desktop.List, WM_MOUSEMOVE, 0, MAKELPARAM(500, 280), SubclassId, 0);
        Require(g_state.PresentationOpacity == 255 && !g_surfaceDirty && !g_framePosted && PassThroughIconPaints(),
            "OLED mouse wake did not clear queued frame and return BehindView mode to pure pass-through");
        // Fallback buffered paint recovering BehindView backdrop must clear baked fences instead of entering pass-through dirty.
        g_backdrop.Error = ERROR_INVALID_HANDLE;
        Require(!g_backdrop.Ready(), "simulated backdrop error did not clear Ready");
        g_state.PresentationOpacity = 255;
        Frame(surface);
        Require(g_backdrop.Ready() && g_backdrop.BehindView() && !g_surfaceDirty && PassThroughIconPaints(),
            "recovering BehindView backdrop after a fallback paint did not schedule clean pass-through transition");
    }
}
int main()
{
    INITCOMMONCONTROLSEX controls = {sizeof(controls), ICC_LISTVIEW_CLASSES}; InitCommonControlsEx(&controls);
    g_instance = GetModuleHandleW(nullptr);
    g_defView = CreateWindowExW(0, L"STATIC", L"Private redraw test", WS_POPUP, 0, 0, 600, 300, nullptr, nullptr, g_instance, nullptr);
    g_list = CreateWindowExW(0, WC_LISTVIEWW, L"Private icons", WS_CHILD | LVS_ICON, 0, 0, 600, 300, g_defView, nullptr, g_instance, nullptr);
    HIMAGELIST images = ImageList_Create(32, 32, ILC_COLOR32, 1, 1); ImageList_AddIcon(images, LoadIconW(nullptr, IDI_INFORMATION));
    SendMessageW(g_list, LVM_SETIMAGELIST, LVSIL_NORMAL, reinterpret_cast<LPARAM>(images));
    LVITEMW item = {}; wchar_t title[] = L"Retained icon"; item.mask = LVIF_TEXT | LVIF_IMAGE; item.pszText = title; item.iImage = 0;
    SendMessageW(g_list, LVM_INSERTITEMW, 0, reinterpret_cast<LPARAM>(&item));
    SetWindowSubclass(g_defView, DefViewProc, SubclassId, 0);
    SetWindowSubclass(g_list, ListProc, SubclassId, 0);
    g_layered = true; g_state.HeaderHeight = 32; g_state.FontHeight = 15; g_state.Count = 1;
    g_token = 0x5A3C91000042ULL;
    int failed = 0;
    auto run = [&](const char* name, const char* scenario, auto body)
    {
        try { body(); std::printf("RedrawTests.cpp::%s | %s | PASS\n", name, scenario); }
        catch (const std::exception& error) { failed++; std::printf("RedrawTests.cpp::%s | %s | FAIL: %s\n", name, scenario, error.what()); }
    };
    run("retained_icons_survive_fence_repaint", "Background and retained glyph remain correct over twenty unchanged paints.", RetainedIcon);
    run("retained_icons_survive_move_and_partial_repaint", "Thirty icon moves and clipped paints preserve the retained glyph.", MovedIcon);
    run("changed_items_refresh_without_alpha_accumulation", "Explorer can repaint a dirty item onto transparent pixels and retain its new image.", ChangedItem);
    run("hide_roll_and_detach_preserve_icons", "Hidden icons return and removing fences leaves no background trails.", HideRestoreAndRemove);
    run("item_identity_survives_index_changes", "Inserting a new item does not transfer an existing icon's pixels to it.", StableIds);
    run("translucent_edges_keep_their_alpha", "Thirty paints do not darken antialiased glyph edges.", TranslucentEdges);
    run("complex_clip_preserves_untouched_pixels", "A disjoint paint region does not bake old backgrounds into cached glyphs.", ComplexClip);
    run("hover_reveal_preserves_icons_and_roll_state", "Thirty header/body/leave cycles reveal retained icons without changing the saved roll state.", HoverReveal);
    run("hover_obeys_visibility_setting_and_drag", "Reveal respects its setting, quick-hide, overlapping fences and an active icon drag.", HoverPolicy);
    run("drag_snap_accounts_for_the_icon_anchor", "Native dragging aligns the image anchor while keeping four complete label cells inside the fence.", AnchorSnap);
    run("attachment_resists_pumped_messages_and_allows_retry", "Nested COM message pumping enters once, exceptions release the guard and successful attachments stay attached.", AttachmentReentrancy);
    run("drag_frames_reuse_shell_identity_until_layout_changes", "120 unchanged frames perform one identity lookup; a moved icon invalidates the snapshot.", CachedDragLayout);
    run("drag_preview_contains_actual_icon_pixels", "The preview copies the retained Explorer glyph inside the fence body.", PreviewIncludesIcons);
    run("oled_fade_sleep_and_wake_preserve_icons", "Eight dim/sleep/wake cycles clear all static pixels and restore original glyph alpha.", OledFadePreservesIcons);
    run("drag_is_pixel_smooth_and_survives_state_publication", "120 pixel-sized moves remain smooth and background state updates cannot cancel the active drag.", SmoothDrag);
    run("oled_mouse_input_wakes_immediately", "A desktop mouse event restores full content visibility in the native message handler.", OledInputWake);
    run("desktop_drag_diagnostic_requires_opt_in", "Normal operation rejects the driver; isolated diagnostics run the real drag path without capturing pointer input.", DiagnosticOptIn);
    run("area_invalidation_batches_all_member_icons", "Retained surfaces issue no owner-data geometry/redraw requests; the classic fallback batches thirty members once.", BatchedInvalidation);
    run("preview_deadlines_follow_monitor_refresh", "Precise deadlines pace 60 Hz and 144 Hz motion and preserve only the remaining timer delay.", PrecisePacing);
    run("monitor_edges_snap_all_corners_and_release", "All four corners, negative origins, small overshoots, scaling and escaping the threshold preserve fence size.", MonitorEdgeSnapping);
    run("post_drop_paints_reuse_identity_and_detect_replacements", "Eighty unchanged idle paints resolve identity once; replacing an item at the same count invalidates the cache.", IdleIdentityCache);
    run("shell_queries_coalesce_pumped_paints_and_always_resume", "Eighty paints coalesce, nested batches release correctly, unrelated callers are rejected, glyphs survive and the fail-safe resumes repainting.", PumpedPaintBatch);
    run("native_snapshot_keys_match_managed_protocol", "ASCII and surrogate-pair keys match the managed wire format; unrelated snapshot requests are rejected.", SnapshotKeys);
    run("queued_paints_schedule_one_final_frame", "Eighty immediate paint requests reuse the displayed frame and schedule a final complete repaint.", CoalescedFrames);
    run("nested_custom_draw_passes_reuse_one_composition", "Even late nested custom-draw passes preserve the composed glyphs; the next independent paint refreshes the final state.", NestedPaintPasses);
    run("position_update_queue_flushes_one_final_composition", "Eighty paints from queued position updates preserve the last frame, then one posted completion refreshes the final state with timeout recovery.", DeferredComposition);
    run("cached_region_presentation_preserves_alpha_and_clip", "Twenty cache replays preserve glyph orientation and fence alpha, clear transparent space, and leave disjoint clipped regions untouched.", CachedPresentationPixels);
    run("overlapping_fences_keep_separate_icon_ownership", "Native movement distinguishes Apps, Games and loose icons even when their fence rectangles overlap.", OverlappingOwnership);
    run("reentrant_custom_draw_preserves_outer_completion", "A nested Explorer paint cannot consume the outer post-paint or leave backgrounds and titles missing.", ReentrantCustomDraw);
    run("cached_draw_completes_explorer_paint_lifecycle", "Cached frames retain control pre/post notifications, skip only item drawing, and restore backgrounds after default target changes.", CachedDrawCompletion);
    run("viewport_scroll_moves_real_items_without_overlap", "Twelve top/bottom scroll cycles move real list items, keep overflow outside hit testing, preserve loose items and accumulate partial wheel notches.", ViewportScrolling);
    run("scrollbar_thumb_obeys_viewport_range_and_roll_state", "Thumb dragging reaches both content endpoints, clamps overshoots and disables the scrollbar on rolled fences.", ViewportScrollbar);
    run("drag_capture_flushes_pending_layout", "A drag cannot mark unpainted scroll geometry reusable or capture a previously queued page.", DragPendingLayout);
    run("drag_preview_excludes_overlapping_neighbors", "An overlapping fence's glyph stays out of the moving fence preview.", PreviewOwnership);
    run("ordinary_explorer_paints_leave_the_icon_target_untouched", "One hundred ordinary paints do no erasing, icon-plane upload or fence redraw; the independent backdrop passes input through.", OrdinaryPaintIsReadOnly);
    run("refresh_position_repair_clears_displaced_glyphs", "A temporary refresh position leaves no painted copy outside the restored fence, even without item redraw notifications there.", RefreshRepairClearsDisplacedGlyphs);
    run("forced_composition_replaces_stale_target_pixels", "A requested composition clears stale pixels while retaining the saved glyphs.", ForcedCompositionClearsRetainedTrails);
    run("explorer_refresh_redraw_restart_recovers_viewports", "Explorer's redraw restart invalidates old geometry, queues one composition and schedules a viewport recovery notification.", ExplorerRefreshResumesRecovery);
    run("preview_transition_repaints_explorer_compositing_owner", "A completed drop invalidates the owning composited view and its children; unfinished position batches defer it.", TransitionInvalidatesCompositingOwner);
    run("read_only_shell_batches_do_not_toggle_visibility_or_redraw", "Eighty unchanged shell readings preserve geometry and drawing state; only actual positioning schedules a new frame.", ReadBatchDoesNotRepaint);
    run("independent_background_preserves_glyph_colors_and_alpha", "Compositing retains opaque and translucent glyph colors over light/dark wallpapers, including OLED opacity.", BackdropPreservesColors);
    run("ordinary_paint_captures_only_the_drawn_item", "A single-item repaint refreshes that glyph and leaves unrelated retained pixels untouched even with a full-viewport DC clip.", CaptureOnlyPaintedItem);
    run("ordinary_item_refresh_replaces_old_glyph_and_label", "Twelve changes on the ordinary Explorer paint path remove previous pixels without full-desktop uploads, and OLED wake retains only the final glyph.", ObservedItemReplacesOldPixels);
    run("ordinary_clipped_refresh_preserves_gaps_and_neighbors", "A disjoint item repaint removes stale glyph pixels while preserving the region gap and unpainted neighboring cells.", ObservedClippedItemPreservesNeighbors);
    run("ordinary_item_refresh_keeps_an_overlapping_neighbour", "An icon drawn after an overlapping neighbour in the same paint clears only its own part and keeps the neighbour's pixels.", ObservedItemKeepsOverlappingNeighbour);
    run("stacked_icons_clear_old_pixels_once_and_keep_no_neighbour_lists", "In a stack of 81 icons with an overlapping neighbour, the first stacked icon clears old pixels but keeps the neighbour, later stacked icons keep what was drawn, and no stacked icon keeps a neighbour list.", StackedIconsAreClearedOnceAndKeepNoLists);
    run("preview_remains_until_replacement_paint_completes", "Drop and cancellation keep the preview through paint preparation, retire it exactly once after completion, and bound paint-failure recovery.", PreviewWaitsForCompletedPaint);
    run("layered_preview_motion_does_not_invalidate_desktop", "120 position-only moves reach exact pixels without desktop invalidation or bitmap uploads.", PreviewMotionDoesNotRepaintDesktop);
    run("unchanged_publications_do_not_change_presentation", "Sequence/controller metadata and unused entries preserve presentation; geometry, opacity and ownership changes are detected.", PublicationIdentityDoesNotChangePresentation);
    run("background_pixel_updates_do_not_reposition_windows", "Twenty background images upload without repeated show, reorder or position changes of desktop children.", BackdropPixelsDoNotRepositionWindows);
    run("transition_dirties_one_complete_item_range", "The source-hide/drop requests one complete item range, and never paints an unfinished positioning batch.", TransitionMarksOneCompleteRange);
    run("stationary_title_click_does_not_repaint_desktop", "A press/release without movement preserves the target and does not start a repaint or preview handoff.", StationaryTitleClickDoesNotPaint);
    run("empty_fence_body_opens_app_menu_and_icons_keep_shell_menu", "Title/body and direct context requests route once with screen coordinates; icons, loose space and hidden/rolled bodies remain shell-owned, and foreground fences win overlaps.", FenceBodyContextMenu);
    run("native_frames_keep_complete_cells_and_equal_margins", "Native sizing matches managed Apps dimensions, stays idempotent and reserves a scrollbar gutter at the bottom-right monitor corner.", FrameCellMargins);
    run("detach_waits_for_pumping_shell_calls_and_paints", "A detach that arrives inside a shell call or icon surface preparation runs only after it returned, and an idle detach runs at once.", DetachWaitsForShellCalls);
    run("delayed_fence_move_is_resent_and_holds_publications", "A fence move the controller did not take is sent again with its publication number, holds back newer publications meanwhile, and is given up after about five seconds.", DelayedNoticeIsResent);
    run("parked_icons_of_scrolled_fences_are_not_reported_as_dragged", "A selection that includes an icon parked off-screen reports only the visible icon as dragged.", ParkedSelectionIsNotDragged);
    run("parked_icons_return_to_free_cells_in_linear_time", "Icons brought back on screen skip occupied and partly covered cells, share the first cell on a full desktop, and five thousand of them are placed quickly.", FreeCellsSkipOccupiedIcons);
    run("hostile_or_half_written_state_is_bounded_or_refused", "Out-of-range counts, cells and coordinates are clamped, a 300 percent title bar is kept, and a publication being written is not taken.", HostileStateIsNormalized);
    run("quick_hide_recovers_when_the_controller_does_not_answer", "A desktop double-click shows hidden icons again when the controller does not respond.", QuickHideRecoversWithoutController);
    run("resized_icon_survives_partial_neighbour_paint_without_dimming", "An icon whose bounding rect changes during a partial paint clipped to a neighbour keeps its glyph and is not dimmed by the backdrop.", ResizedIconSurvivesPartialNeighbourPaint);
    run("all_four_resize_corners_use_diagonal_cursors", "All four fence resize corners return the matching diagonal resize cursor.", AllFourResizeCornersUseDiagonalCursors);
    run("protocol_v10_rejects_foreign_tokens_on_control_messages", "Control messages with a mismatched token are refused and leave native state untouched.", ProtocolV10RejectsForeignTokens);
    run("backdrop_sits_behind_defview_and_recovers_z_order", "Hosted DefView places the backdrop as a sibling directly below DefView above WorkerW, ignores icon revisions, and restores Z-order on displacement.", BackdropSitsBehindDefViewAndRecoversZOrder);
    run("behind_view_normal_paints_pass_through_without_corrupting_selections", "Fifty BehindView paints leave selection boxes and icons untouched with zero uploads, while rolled fences skip only hidden items.", BehindViewNormalPaintsPassThroughWithoutCorruptingSelections);
    run("focus_or_selection_change_invalidates_buffered_item_rects", "Selection and focus changes clear cached item layout reusability so buffered paints refresh LVIR_BOUNDS.", FocusOrSelectionChangeInvalidatesBufferedItemRects);
    run("behind_view_drag_keeps_stationary_click_silent_and_captures_on_move", "BehindView title clicks do zero repaints while dragging captures fence icons on first move and retires the preview on pass-through completion.", BehindViewDragKeepsStationaryClickSilentAndCapturesOnMove);
    run("behind_view_oled_fade_and_wake_returns_to_passthrough", "BehindView OLED dim and sleep clear static pixels and waking restores pure native pass-through.", BehindViewOledFadeAndWakeReturnsToPassThrough);
    KillTimer(g_list, HoverTimer);
    RemoveWindowSubclass(g_list, ListProc, SubclassId);
    RemoveWindowSubclass(g_defView, DefViewProc, SubclassId); DestroyWindow(g_defView); g_icons.Reset(); ImageList_Destroy(images);
    if (g_font) DeleteObject(g_font);
    return failed;
}
