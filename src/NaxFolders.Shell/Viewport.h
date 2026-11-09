#pragma once
#include "Protocol.h"
#include <algorithm>
#include <cmath>

namespace nax
{
    inline int MaximumScrollRow(const SharedFence& fence)
    {
        int columns = (std::max)(1, fence.Columns);
        return (std::max)(0, ((std::max)(0, fence.ItemCount) + columns - 1) / columns - (std::max)(1, fence.VisibleRows));
    }
    inline POINT ViewportPosition(const SharedState& state, int ownerIndex)
    {
        const auto& owner = state.Owners[ownerIndex];
        const auto& fence = state.Fences[owner.Fence];
        int columns = (std::max)(1, fence.Columns), row = owner.Order / columns;
        int cw = (std::max)(16, state.CellWidth), ch = (std::max)(16, state.CellHeight);
        if (row >= fence.ScrollRow && row < fence.ScrollRow + (std::max)(1, fence.VisibleRows))
            return {fence.SlotLeft + owner.Order % columns * cw, fence.SlotTop + (row - fence.ScrollRow) * ch};
        int x = state.AlignToGrid ? state.GridOriginX + static_cast<int>(std::ceil((-30000.0 - state.GridOriginX) / cw)) * cw : -30000;
        return {x, (state.AlignToGrid ? state.GridOriginY : 0) + ownerIndex * ch};
    }
    inline RECT ScrollTrack(const SharedFence& fence, int header)
    {
        return {fence.Right - 12, fence.Top + header + 4, fence.Right - 4, (std::max)(fence.Top + header + 5, fence.Bottom - 4)};
    }
    inline RECT ScrollThumb(const SharedFence& fence, int header)
    {
        RECT track = ScrollTrack(fence, header);
        int height = track.bottom - track.top;
        int total = (std::max)(1, MaximumScrollRow(fence) + (std::max)(1, fence.VisibleRows));
        int thumb = (std::min)(height, (std::max)(18, height * (std::max)(1, fence.VisibleRows) / total));
        int top = track.top + (MaximumScrollRow(fence) ? (height - thumb) * fence.ScrollRow / MaximumScrollRow(fence) : 0);
        return {track.left, top, track.right, top + thumb};
    }
    inline int ScrollRowAt(const SharedFence& fence, int header, int pointerY, int grab)
    {
        RECT track = ScrollTrack(fence, header), thumb = ScrollThumb(fence, header);
        int travel = track.bottom - track.top - (thumb.bottom - thumb.top);
        if (travel <= 0) return 0;
        return (std::clamp)(static_cast<int>(std::round(static_cast<double>(pointerY - grab - track.top) * MaximumScrollRow(fence) / travel)), 0, MaximumScrollRow(fence));
    }
}
