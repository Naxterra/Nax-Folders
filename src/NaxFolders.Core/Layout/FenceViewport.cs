namespace NaxFolders.Core.Layout;

/// <summary>A fixed fence viewport over ordered rows of real desktop items.</summary>
public sealed record FenceViewport(int Left, int Top, int Columns, int Rows, int Count, int FirstRow)
{
    public const int ScrollbarWidth = 12;
    public int TotalRows => (Count + Columns - 1) / Columns;
    public int MaxFirstRow => Math.Max(0, TotalRows - Rows);
    public bool CanScroll => MaxFirstRow > 0;

    public static FenceViewport Create(FenceGrid grid, PixelRect rect, int count, int firstRow)
    {
        var (left, top) = grid.FirstSlot(rect);
        int rows = Math.Max(1, (rect.Bottom - grid.Padding / 2 - top) / grid.CellHeight);
        int columns = grid.Columns(rect);
        if (count > (long)columns * rows)
            columns = Math.Max(1, (rect.Right - ScrollbarWidth - grid.Padding - (left - grid.AnchorInset)) / grid.CellWidth);
        int maximum = Math.Max(0, (count + columns - 1) / columns - rows);
        return new(left, top, columns, rows, count, Math.Clamp(firstRow, 0, maximum));
    }

    public bool IsVisible(int index) => index / Columns >= FirstRow && index / Columns < FirstRow + Rows;

    // Non-visible items stay outside the desktop's client area, so Explorer cannot hit an invisible item belonging to
    // another fence. The module brings them back to free desktop cells before detaching, including controller crashes.
    public (int X, int Y) Position(FenceGrid grid, int index, int ownerIndex)
    {
        if (IsVisible(index)) return (Left + index % Columns * grid.CellWidth, Top + (index / Columns - FirstRow) * grid.CellHeight);
        int x = grid.Origin is { } origin ? origin.X + (int)Math.Ceiling((-30000.0 - origin.X) / grid.CellWidth) * grid.CellWidth : -30000;
        return (x, (grid.Origin?.Y ?? 0) + ownerIndex * grid.CellHeight);
    }

    public static bool IsParked((int X, int Y) point) => point.X <= -20000;
    public int SlotAt(FenceGrid grid, int x, int y) => Math.Clamp(FirstRow * Columns + Math.Max(0, (y - Top) / grid.CellHeight) * Columns
        + Math.Clamp((x - Left + grid.CellWidth / 2) / grid.CellWidth, 0, Columns), 0, Count);
}
