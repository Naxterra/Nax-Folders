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
            PixelRect left = result[a], right = result[b], area = areas[a];
            if (current[a].Right <= current[b].Left && left.Right > right.Left && left.Top < right.Bottom && left.Bottom > right.Top)
            {
                int gap = current[b].Left - current[a].Right;
                if (left.Right + gap + Width <= area.Right && current[b].Right != area.Right)
                    result[b] = right with { Left = left.Right + gap, Right = left.Right + gap + Width };
                else if (right.Left - gap - Width >= area.Left)
                    result[a] = left with { Left = right.Left - gap - Width, Right = right.Left - gap };
            }
            if (current[a].Bottom <= current[b].Top && left.Bottom > right.Top && left.Left < right.Right && left.Right > right.Left)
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
}
