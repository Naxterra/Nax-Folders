#pragma once

namespace nax
{
    // Only nearby edges attract the fence. Both axes can snap together at a work-area corner.
    inline RECT SnapEdges(RECT rect, const RECT& area, int distance)
    {
        int left = area.left - rect.left, right = area.right - rect.right;
        int top = area.top - rect.top, bottom = area.bottom - rect.bottom;
        int dx = abs(left) <= abs(right) ? left : right;
        int dy = abs(top) <= abs(bottom) ? top : bottom;
        if (abs(dx) <= distance && rect.right - rect.left <= area.right - area.left) OffsetRect(&rect, dx, 0);
        if (abs(dy) <= distance && rect.bottom - rect.top <= area.bottom - area.top) OffsetRect(&rect, 0, dy);
        return rect;
    }
    inline bool TouchesWorkEdge(const RECT& rect, const RECT& area)
    {
        return rect.left == area.left || rect.right == area.right || rect.top == area.top || rect.bottom == area.bottom;
    }
}
