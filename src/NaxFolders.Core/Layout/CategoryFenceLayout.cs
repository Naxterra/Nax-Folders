namespace NaxFolders.Core.Layout;

/// <summary>A common visual grid for the application and game categories.</summary>
public sealed record CategoryFenceLayout(int Columns, int Rows, int Width, int Height)
{
    public static CategoryFenceLayout Create(IEnumerable<int> counts, FenceGrid grid, int availableWidth, int availableHeight)
    {
        int count = Math.Max(1, counts.DefaultIfEmpty(0).Max());
        int maximumColumns = Math.Max(1, (availableWidth - 2 * grid.Padding - FenceViewport.ScrollbarWidth) / grid.CellWidth);
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(count * 1.3)), Math.Min(3, maximumColumns), maximumColumns);
        int maximumRows = Math.Max(1, (availableHeight - grid.HeaderHeight - grid.Padding) / grid.CellHeight);
        int rows = (int)Math.Clamp(((long)count + columns - 1) / columns, 1, maximumRows);
        int gutter = count > (long)columns * rows ? FenceViewport.ScrollbarWidth : 0;
        return new(columns, rows, columns * grid.CellWidth + 2 * grid.Padding + gutter,
            rows * grid.CellHeight + grid.HeaderHeight + grid.Padding);
    }

    /// <summary>
    /// The layout after new items overflowed a matched pair: the columns the user has stay, and only the rows that the
    /// overflowing frames need are added. A frame that already scrolled does not decide the height, so it keeps scrolling
    /// instead of pulling both frames to its full size. The scrollbar gutter stays while any frame still scrolls.
    /// </summary>
    public static CategoryFenceLayout Grow(int columns, int currentRows, IEnumerable<int> overflowingCounts, IEnumerable<int> allCounts, FenceGrid grid, int availableHeight)
    {
        columns = Math.Max(1, columns);
        int maximumRows = Math.Max(1, (availableHeight - grid.HeaderHeight - grid.Padding) / grid.CellHeight);
        long needed = ((long)Math.Max(1, overflowingCounts.DefaultIfEmpty(0).Max()) + columns - 1) / columns;
        int rows = Math.Max(Math.Max(1, currentRows), (int)Math.Min(maximumRows, needed));
        int gutter = allCounts.Any(count => count > (long)columns * rows) ? FenceViewport.ScrollbarWidth : 0;
        return new(columns, rows, columns * grid.CellWidth + 2 * grid.Padding + gutter, rows * grid.CellHeight + grid.HeaderHeight + grid.Padding);
    }

    /// <summary>The icon rows of a frame.</summary>
    public static int RowsOf(PixelRect rect, FenceGrid grid) => Math.Max(1, (rect.Height - grid.HeaderHeight - grid.Padding) / grid.CellHeight);

    /// <summary>The icon columns of a frame, with or without a scrollbar gutter.</summary>
    public static int ColumnsOf(PixelRect rect, FenceGrid grid)
    {
        int cells = rect.Width - 2 * grid.Padding;
        return Math.Max(1, (cells % grid.CellWidth == 0 ? cells : cells - FenceViewport.ScrollbarWidth) / grid.CellWidth);
    }

    /// <summary>
    /// A matched frame grows only when new items made it overflow. The caller counts as "before" every member that was
    /// already known, so a renamed file or an existing icon the user dragged in does not count as new. A frame that
    /// already scrolled before keeps the size the user chose.
    /// </summary>
    public static bool ShouldGrow(FenceGrid grid, PixelRect rect, int countBefore, int countNow) =>
        countNow > countBefore && !FenceViewport.Create(grid, rect, countBefore, 0).CanScroll && FenceViewport.Create(grid, rect, countNow, 0).CanScroll;

    public IReadOnlyList<PixelRect> Place(IReadOnlyList<PixelRect> current, IReadOnlyList<PixelRect> areas)
    {
        if (current.Count != areas.Count) throw new ArgumentException("Each fence needs a work area.");
        var result = current.Select((rect, i) =>
        {
            PixelRect area = areas[i];
            int x = rect.Right == area.Right ? area.Right - Width : Math.Clamp(rect.Left, area.Left, Math.Max(area.Left, area.Right - Width));
            int y = rect.Bottom == area.Bottom ? area.Bottom - Height : Math.Clamp(rect.Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
            return new PixelRect(x, y, x + Width, y + Height);
        }).ToArray();
        // Keep adjacent categories adjacent when the smaller frame grows. Intentional overlaps stay intentional.
        for (int a = 0; a < result.Length; a++) for (int b = 0; b < result.Length; b++)
        {
            if (a == b || areas[a] != areas[b]) continue;
            PixelRect area = areas[a];
            PixelRect left = result[a], right = result[b];
            if (current[a].Right <= current[b].Left && Overlap(left, right))
            {
                int gap = current[b].Left - current[a].Right;
                if (left.Right + gap + Width <= area.Right && current[b].Right != area.Right)
                    result[b] = right with { Left = left.Right + gap, Right = left.Right + gap + Width };
                else if (right.Left - gap - Width >= area.Left)
                    result[a] = left with { Left = right.Left - gap - Width, Right = right.Left - gap };
            }
            // A frame that sat diagonally is checked again with the position the first step gave it, so a move that already
            // separated the frames is not overwritten by a second one.
            left = result[a]; right = result[b];
            if (current[a].Bottom <= current[b].Top && Overlap(left, right))
            {
                int gap = current[b].Top - current[a].Bottom;
                if (left.Bottom + gap + Height <= area.Bottom && current[b].Bottom != area.Bottom)
                    result[b] = right with { Top = left.Bottom + gap, Bottom = left.Bottom + gap + Height };
                else if (right.Top - gap - Height >= area.Top)
                    result[a] = left with { Top = right.Top - gap - Height, Bottom = right.Top - gap };
            }
        }
        return result;
    }

    private static bool Overlap(PixelRect a, PixelRect b) => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
}
