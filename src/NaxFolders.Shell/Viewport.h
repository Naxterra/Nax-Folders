#pragma once
#include "Protocol.h"
#include <algorithm>
#include <cmath>
#include <cstdlib>
#include <vector>

namespace nax
{
    inline RECT FitViewportSize(const SharedState& state, const SharedFence& fence, RECT rect, const RECT& area)
    {
        if (state.AlignToGrid) return rect;
        int cw = (std::max)(16, state.CellWidth), ch = (std::max)(16, state.CellHeight), pad = state.Padding;
        int maximumRows = (std::max)(1, static_cast<int>((area.bottom - area.top - state.HeaderHeight - pad) / ch));
        int minimumRows = (std::min)(maximumRows, (std::max)(1, (60 - state.HeaderHeight - pad + ch - 1) / ch));
        int rows = (std::clamp)(static_cast<int>((rect.bottom - rect.top - state.HeaderHeight - pad) / ch), minimumRows, maximumRows);
        auto columns = [&](int gutter)
        {
            int maximum = (std::max)(1, static_cast<int>((area.right - area.left - 2 * pad - gutter) / cw));
            int minimum = (std::min)(maximum, (std::max)(1, (120 - 2 * pad - gutter + cw - 1) / cw));
            return (std::clamp)(static_cast<int>((rect.right - rect.left - 2 * pad - gutter) / cw), minimum, maximum);
        };
        int count = columns(0);
        int gutter = fence.ItemCount > static_cast<long long>(count) * rows ? 12 : 0;
        int width = columns(gutter) * cw + 2 * pad + gutter;
        int height = rows * ch + state.HeaderHeight + pad;
        int left = rect.right == area.right ? area.right - width : (std::clamp)(static_cast<int>(rect.left), static_cast<int>(area.left), (std::max)(static_cast<int>(area.left), static_cast<int>(area.right) - width));
        int top = rect.bottom == area.bottom ? area.bottom - height : (std::clamp)(static_cast<int>(rect.top), static_cast<int>(area.top), (std::max)(static_cast<int>(area.top), static_cast<int>(area.bottom) - height));
        return {left, top, left + width, top + height};
    }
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
    // Parked icons lie near x = -30000; the same threshold as FenceViewport.IsParked in Nax-Folders.
    inline bool IsParkedPosition(POINT point) { return point.x <= -20000; }

    // Free icon cells for count icons, row by row from the top left of area, skipping every cell an occupied icon covers
    // part of. One occupancy grid keeps the work linear in the number of icons. When the desktop is full, the remaining
    // icons share the first cell rather than staying off-screen.
    inline std::vector<POINT> FreeCells(const std::vector<POINT>& occupied, size_t count, RECT area, int gridX, int gridY, int cw, int ch, int inset)
    {
        int originX = gridX + inset, originY = gridY;
        int right = static_cast<int>(area.right), bottom = static_cast<int>(area.bottom);
        int columns = right - originX - cw + inset < 0 ? 0 : (right - originX - cw + inset) / cw + 1;
        int rows = bottom - originY - ch < 0 ? 0 : (bottom - originY - ch) / ch + 1;
        if (static_cast<long long>(columns) * rows > 1 << 20) columns = rows = 0;
        std::vector<bool> taken(static_cast<size_t>(columns) * rows);
        for (POINT p : occupied)
        {
            int column = static_cast<int>(std::floor(static_cast<double>(p.x - originX) / cw));
            int row = static_cast<int>(std::floor(static_cast<double>(p.y - originY) / ch));
            for (int c = column - 1; c <= column + 1; c++)
                for (int r = row - 1; r <= row + 1; r++)
                    if (c >= 0 && c < columns && r >= 0 && r < rows && std::abs(p.x - (originX + c * cw)) < cw && std::abs(p.y - (originY + r * ch)) < ch)
                        taken[static_cast<size_t>(r) * columns + c] = true;
        }
        std::vector<POINT> cells;
        size_t next = 0;
        for (size_t i = 0; i < count; i++)
        {
            while (next < taken.size() && taken[next]) next++;
            POINT free = {originX, originY};
            if (next < taken.size())
            {
                free = {originX + static_cast<int>(next % columns) * cw, originY + static_cast<int>(next / columns) * ch};
                taken[next] = true;
            }
            cells.push_back(free);
        }
        return cells;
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
