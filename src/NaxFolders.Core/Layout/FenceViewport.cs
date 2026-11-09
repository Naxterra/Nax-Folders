namespace NaxFolders.Core.Layout;

/// <summary>A fixed fence viewport over ordered rows of real desktop items.</summary>
public sealed record FenceViewport(int Left, int Top, int Columns, int Rows, int Count, int FirstRow)
{
    public const int ScrollbarWidth = 12;
    public int TotalRows => (Count + Columns - 1) / Columns;
    public int MaxFirstRow => Math.Max(0, TotalRows - Rows);
    public bool CanScroll => MaxFirstRow > 0;

    /// <summary>Fits free-positioned frames to complete cells, with the same padding and a separate scrollbar gutter.</summary>
    public static PixelRect FitSize(FenceGrid grid, PixelRect rect, int count, PixelRect area)
    {
        if (grid.Origin is not null) return rect;
        int maximumRows = Math.Max(1, (area.Height - grid.HeaderHeight - grid.Padding) / grid.CellHeight);
        int minimumRows = Math.Min(maximumRows, Math.Max(1, ((int)MonitorSetup.MinFenceHeight - grid.HeaderHeight - grid.Padding + grid.CellHeight - 1) / grid.CellHeight));
        int rows = Math.Clamp((rect.Height - grid.HeaderHeight - grid.Padding) / grid.CellHeight, minimumRows, maximumRows);
        int Columns(int gutter)
        {
            int maximum = Math.Max(1, (area.Width - 2 * grid.Padding - gutter) / grid.CellWidth);
            int minimum = Math.Min(maximum, Math.Max(1, ((int)MonitorSetup.MinFenceWidth - 2 * grid.Padding - gutter + grid.CellWidth - 1) / grid.CellWidth));
            return Math.Clamp((rect.Width - 2 * grid.Padding - gutter) / grid.CellWidth, minimum, maximum);
        }
        int columns = Columns(0);
        int gutter = count > (long)columns * rows ? ScrollbarWidth : 0;
        columns = Columns(gutter);
        int width = columns * grid.CellWidth + 2 * grid.Padding + gutter;
        int height = rows * grid.CellHeight + grid.HeaderHeight + grid.Padding;
        int left = rect.Right == area.Right ? area.Right - width : Math.Clamp(rect.Left, area.Left, Math.Max(area.Left, area.Right - width));
        int top = rect.Bottom == area.Bottom ? area.Bottom - height : Math.Clamp(rect.Top, area.Top, Math.Max(area.Top, area.Bottom - height));
        return new(left, top, left + width, top + height);
    }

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
