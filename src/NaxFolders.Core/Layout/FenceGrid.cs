namespace NaxFolders.Core.Layout;

/// <summary>A rectangle in whole pixels of Explorer's desktop icon view.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>
/// Where Explorer's icons sit inside a fence: Explorer's own icon cells below the title bar, filled row by row in the
/// fence's item order. When Explorer aligns icons to its grid (<paramref name="Origin"/> set), every icon snaps to cells
/// that start at the grid origin, so the slots lie on that grid too and fences snap to it, which keeps the margins even.
/// Without Explorer's grid, the slots start right inside the fence and fences are not snapped.
/// AnchorInset accounts for Explorer positioning the image inside a wider label cell.
/// </summary>
public sealed record FenceGrid(int HeaderHeight, int CellWidth, int CellHeight, int Padding, (int X, int Y)? Origin = null, int AnchorInset = 0)
{
    public PixelRect Body(PixelRect fence) => fence with { Top = Math.Min(fence.Bottom, fence.Top + HeaderHeight) };

    /// <summary>The first grid line at or after the value.</summary>
    private static int AlignUp(int value, int origin, int cell) => origin + (int)Math.Ceiling((value - origin) / (double)cell) * cell;

    /// <summary>The nearest grid line.</summary>
    private static int AlignNearest(int value, int origin, int cell) => origin + (int)Math.Round((value - origin) / (double)cell) * cell;

    internal (int Left, int Top) FirstSlot(PixelRect fence)
    {
        int left = fence.Left + Padding + AnchorInset, top = Body(fence).Top + Padding / 2;
        return Origin is { } origin ? (AlignUp(left, origin.X, CellWidth), AlignUp(top, origin.Y, CellHeight)) : (left, top);
    }

    public int Columns(PixelRect fence) => Math.Max(1, (fence.Right - Padding - (FirstSlot(fence).Left - AnchorInset)) / CellWidth);

    /// <summary>The top left icon position of every slot for the given number of items.</summary>
    public IReadOnlyList<(int X, int Y)> Slots(PixelRect fence, int count)
    {
        int columns = Columns(fence);
        (int left, int top) = FirstSlot(fence);
        var slots = new List<(int, int)>(count);
        for (int index = 0; index < count; index++) slots.Add((left + index % columns * CellWidth, top + index / columns * CellHeight));
        return slots;
    }

    /// <summary>The height a fence needs so that all its items fit, at least its current height.</summary>
    public int HeightFor(PixelRect fence, int count)
    {
        int rows = Math.Max(1, (count + Columns(fence) - 1) / Columns(fence));
        return Math.Max(fence.Height, FirstSlot(fence).Top - fence.Top + rows * CellHeight + Padding / 2);
    }

    /// <summary>
    /// Moves and sizes a fence so its first slot lies on the grid with an even margin and its size holds whole columns
    /// and rows, as Fences does when a fence is dropped. The result stays inside the area (the work area), moving by
    /// whole cells, so snapping a fence at a screen edge gives the same result every time. Without Explorer's grid the
    /// fence is returned unchanged.
    /// </summary>
    public PixelRect Snap(PixelRect fence, PixelRect area)
    {
        if (Origin is not { } origin) return fence;
        // A monitor-edge drop stays flush with that edge; individual icon slots still align to Explorer's grid.
        if (fence.Left == area.Left || fence.Right == area.Right || fence.Top == area.Top || fence.Bottom == area.Bottom) return fence;
        int offsetX = Padding + AnchorInset, offsetY = HeaderHeight + Padding / 2;
        int columns = Math.Max(1, (int)Math.Round((fence.Width - 2 * Padding) / (double)CellWidth));
        int rows = Math.Max(1, (int)Math.Round((fence.Height - HeaderHeight - Padding) / (double)CellHeight));
        columns = Math.Max(1, Math.Min(columns, (area.Width - 2 * Padding) / CellWidth));
        rows = Math.Max(1, Math.Min(rows, (area.Height - HeaderHeight - Padding) / CellHeight));
        int width = columns * CellWidth + 2 * Padding, height = HeaderHeight + Padding + rows * CellHeight;
        int left = AlignNearest(fence.Left + offsetX, origin.X, CellWidth) - offsetX;
        int top = AlignNearest(fence.Top + offsetY, origin.Y, CellHeight) - offsetY;
        while (left < area.Left) left += CellWidth;
        while (top < area.Top) top += CellHeight;
        while (left + width > area.Right && left - CellWidth >= area.Left) left -= CellWidth;
        while (top + height > area.Bottom && top - CellHeight >= area.Top) top -= CellHeight;
        return new PixelRect(left, top, left + width, top + height);
    }

    /// <summary>The slot index an item dropped at this point should take, counted in the list without the item itself.</summary>
    public int SlotAt(PixelRect fence, int x, int y, int count)
    {
        if (count <= 0) return 0;
        // Reading order: the row under the point, then the column whose middle the point passed.
        (int left, int top) = FirstSlot(fence);
        int columns = Columns(fence);
        int row = Math.Max(0, (y - top) / CellHeight);
        int column = Math.Clamp((x - left + CellWidth / 2) / CellWidth, 0, columns);
        long index = (long)row * columns + column;
        return (int)Math.Min(index, count);
    }

    /// <summary>
    /// The grid origin Explorer uses, taken from the icon positions: the most common position modulo the cell size. Only
    /// meaningful while Explorer aligns icons to its grid, when every icon lies on it.
    /// </summary>
    public static (int X, int Y) OriginOf(IEnumerable<(int X, int Y)> positions, int cellWidth, int cellHeight)
    {
        static int Mod(int value, int cell) => ((value % cell) + cell) % cell;
        var counts = positions.GroupBy(p => (Mod(p.X, cellWidth), Mod(p.Y, cellHeight))).OrderByDescending(group => group.Count()).FirstOrDefault();
        return counts?.Key ?? (0, 0);
    }
}

/// <summary>A fence as the membership check sees it.</summary>
public sealed record FenceArea(Guid FenceId, Guid TabId, PixelRect Rect, bool RolledUp, IReadOnlyList<string> Members, int ScrollRow = 0);

/// <summary>An item that moved into a fence at a slot, or out of all fences (target null).</summary>
public sealed record MembershipChange(string ItemId, Guid? FenceId, Guid? TabId, int Index);

public static class FenceMembership
{
    /// <summary>
    /// Compares where Explorer shows the icons with the fences after the user dragged icons, looking only at the dragged
    /// icons that moved since the previous reading. A dragged icon whose middle lies in a fence body joins it or is
    /// reordered at the slot under its image anchor; a dragged member whose middle left its fence body leaves it. Any number of
    /// icons may be dragged together. Icons that Explorer moved by itself ("Sort by", auto arrange making room during a
    /// drag, a refresh) or that were somewhere else at start never change fences: members are brought back into their
    /// fences instead. Icons of rolled-up fences are hidden and cannot move, so those fences are skipped. Later fences lie
    /// on top.
    /// </summary>
    public static IReadOnlyList<MembershipChange> Compare(IReadOnlyList<FenceArea> fences, IReadOnlyDictionary<string, (int X, int Y)> itemPositions,
        IReadOnlyDictionary<string, (int X, int Y)>? previousPositions, IReadOnlySet<string>? draggedItems, FenceGrid grid)
    {
        var changes = new List<MembershipChange>();
        if (previousPositions is null || draggedItems is null || draggedItems.Count == 0) return changes;
        var memberOf = new Dictionary<string, FenceArea>(StringComparer.OrdinalIgnoreCase);
        foreach (FenceArea fence in fences)
        {
            foreach (string id in fence.Members) memberOf.TryAdd(id, fence);
        }
        // Explorer enumerates by view index, which need not match the order of the dropped selection. Use the final
        // geometry so a multi-item drop has the same reading order even after Explorer sorts its internal item list.
        foreach (var (id, position) in itemPositions.OrderBy(pair => pair.Value.Y).ThenBy(pair => pair.Value.X).ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!draggedItems.Contains(id) || !previousPositions.TryGetValue(id, out var previous) || previous == position) continue;
            // An icon of a row its fence scrolled out of view lies parked off-screen. It moves only along with a selection
            // that included it (Ctrl+A); the user never dragged it on purpose, so it stays in its fence.
            if (FenceViewport.IsParked(previous)) continue;
            int x = position.X - grid.AnchorInset + grid.CellWidth / 2, y = position.Y + grid.CellHeight / 2;
            FenceArea? target = null;
            for (int index = fences.Count - 1; index >= 0; index--)
            {
                if (fences[index].RolledUp) continue;
                if (grid.Body(fences[index].Rect).Contains(x, y))
                {
                    target = fences[index];
                    break;
                }
            }
            memberOf.TryGetValue(id, out FenceArea? current);
            if (current is { RolledUp: true }) continue;
            if (target is { RolledUp: true }) target = null;
            if (target is not null)
            {
                // SlotAt takes the icon anchor. Adding half a cell here a second time selected the following column.
                int slot = FenceViewport.Create(grid, target.Rect, target.Members.Count, target.ScrollRow).SlotAt(grid, position.X, position.Y);
                int oldSlot = current is null ? -1 : current.Members.ToList().FindIndex(member => string.Equals(member, id, StringComparison.OrdinalIgnoreCase));
                if (!ReferenceEquals(target, current) || oldSlot != slot)
                    changes.Add(new MembershipChange(id, target.FenceId, target.TabId, slot));
            }
            else if (target is null && current is not null)
            {
                changes.Add(new MembershipChange(id, null, null, 0));
            }
        }
        return changes;
    }
}
