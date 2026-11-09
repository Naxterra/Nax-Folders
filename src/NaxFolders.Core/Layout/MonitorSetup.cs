using NaxFolders.Core.Model;

namespace NaxFolders.Core.Layout;

/// <summary>Identifies monitor setups and carries an arrangement from one setup to another.</summary>
public static class MonitorSetup
{
    public const double MinFenceWidth = 120;
    public const double MinFenceHeight = 60;

    /// <summary>A key that is the same whenever the same monitors are arranged the same way.</summary>
    public static string KeyOf(IEnumerable<MonitorInfo> monitors) =>
        string.Join("|", monitors.Select(monitor => monitor.Key).Order(StringComparer.Ordinal));

    public static MonitorInfo PrimaryOf(IReadOnlyList<MonitorInfo> monitors) =>
        monitors.FirstOrDefault(monitor => monitor.Primary) ?? monitors[0];

    /// <summary>
    /// Maps an arrangement made for other monitors onto these: each fence and icon goes to the matching monitor (same
    /// position, then same order, then the primary one), keeps its relative position and its size, and is pulled into
    /// the work area.
    /// </summary>
    public static Arrangement Adapt(Arrangement source, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("At least one monitor is needed.", nameof(monitors));
        var result = new Arrangement { Monitors = monitors.Select(Copy).ToList() };
        foreach (var (id, placement) in source.Fences)
        {
            (MonitorInfo from, MonitorInfo to) = Match(source.Monitors, placement.Monitor, monitors);
            var moved = new FencePlacement
            {
                Monitor = to.Key,
                X = Scale(placement.X, from.WidthDip, to.WidthDip),
                Y = Scale(placement.Y, from.HeightDip, to.HeightDip),
                Width = placement.Width,
                Height = placement.Height,
                RolledUp = placement.RolledUp,
                ScrollRow = placement.ScrollRow,
            };
            result.Fences[id] = ClampFence(moved, to);
        }
        foreach (var (id, placement) in source.Icons)
        {
            (MonitorInfo from, MonitorInfo to) = Match(source.Monitors, placement.Monitor, monitors);
            var moved = new IconPlacement
            {
                Monitor = to.Key,
                X = Scale(placement.X, from.WidthDip, to.WidthDip),
                Y = Scale(placement.Y, from.HeightDip, to.HeightDip),
            };
            result.Icons[id] = moved;
        }
        return result;
    }

    /// <summary>Makes sure a fence is on an existing monitor, fits its work area and has a usable size.</summary>
    public static FencePlacement ClampFence(FencePlacement placement, MonitorInfo monitor)
    {
        RectD work = monitor.WorkAreaDip;
        double width = Finite(placement.Width, 320);
        double height = Finite(placement.Height, 220);
        width = Math.Clamp(width, Math.Min(MinFenceWidth, work.Width), Math.Max(MinFenceWidth, work.Width));
        height = Math.Clamp(height, Math.Min(MinFenceHeight, work.Height), Math.Max(MinFenceHeight, work.Height));
        double x = Math.Clamp(Finite(placement.X, work.X), work.X, Math.Max(work.X, work.Right - width));
        double y = Math.Clamp(Finite(placement.Y, work.Y), work.Y, Math.Max(work.Y, work.Bottom - height));
        return new FencePlacement { Monitor = monitor.Key, X = x, Y = y, Width = width, Height = height,
            RolledUp = placement.RolledUp, ScrollRow = Math.Clamp(placement.ScrollRow, 0, 4095) };
    }

    /// <summary>The monitor a placement belongs to in the current setup; unknown monitors fall back to the primary one.</summary>
    public static MonitorInfo Resolve(IReadOnlyList<MonitorInfo> monitors, string key) =>
        monitors.FirstOrDefault(monitor => monitor.Key == key) ?? PrimaryOf(monitors);

    private static (MonitorInfo From, MonitorInfo To) Match(List<MonitorInfo> oldMonitors, string key, IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo? from = oldMonitors.FirstOrDefault(monitor => monitor.Key == key);
        MonitorInfo? same = monitors.FirstOrDefault(monitor => monitor.Key == key);
        if (same is not null) return (from ?? same, same);
        if (from is null)
        {
            MonitorInfo primary = PrimaryOf(monitors);
            return (primary, primary);
        }
        MonitorInfo? sameOrigin = monitors.FirstOrDefault(monitor => monitor.Left == from.Left && monitor.Top == from.Top);
        if (sameOrigin is not null) return (from, sameOrigin);
        if (from.Primary) return (from, PrimaryOf(monitors));
        List<MonitorInfo> oldOrder = oldMonitors.OrderBy(monitor => monitor.Left).ThenBy(monitor => monitor.Top).ToList();
        List<MonitorInfo> newOrder = monitors.OrderBy(monitor => monitor.Left).ThenBy(monitor => monitor.Top).ToList();
        int index = oldOrder.IndexOf(from);
        return (from, index >= 0 && index < newOrder.Count ? newOrder[index] : PrimaryOf(monitors));
    }

    private static double Scale(double value, double from, double to) =>
        from > 0 && double.IsFinite(value) ? value / from * to : 0;

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;

    private static MonitorInfo Copy(MonitorInfo monitor) => new()
    {
        Left = monitor.Left,
        Top = monitor.Top,
        Width = monitor.Width,
        Height = monitor.Height,
        WorkLeft = monitor.WorkLeft,
        WorkTop = monitor.WorkTop,
        WorkWidth = monitor.WorkWidth,
        WorkHeight = monitor.WorkHeight,
        Scale = monitor.Scale,
        Primary = monitor.Primary,
    };
}

/// <summary>Grid and edge snapping for fences and loose icons.</summary>
public static class Snapping
{
    /// <summary>Moves a rectangle's edges onto nearby edges of the area or of other rectangles, keeping its size.</summary>
    public static RectD SnapMove(RectD moving, IEnumerable<RectD> others, RectD area, double threshold, double gap)
    {
        var xs = new List<double> { area.X, area.Right - moving.Width };
        var ys = new List<double> { area.Y, area.Bottom - moving.Height };
        foreach (RectD other in others)
        {
            // Side by side with a gap, or aligned edges when stacked.
            xs.AddRange([other.Right + gap, other.X - gap - moving.Width, other.X, other.Right - moving.Width]);
            ys.AddRange([other.Bottom + gap, other.Y - gap - moving.Height, other.Y, other.Bottom - moving.Height]);
        }
        return moving with { X = Nearest(moving.X, xs, threshold), Y = Nearest(moving.Y, ys, threshold) };
    }

    private static double Nearest(double value, List<double> candidates, double threshold)
    {
        double best = value;
        double bestDistance = threshold;
        foreach (double candidate in candidates)
        {
            double distance = Math.Abs(candidate - value);
            if (distance <= bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>The nearest grid cell's top left corner inside the area.</summary>
    public static (double X, double Y) SnapToGrid(double x, double y, RectD area, double cellWidth, double cellHeight)
    {
        int column = Math.Max(0, (int)Math.Round((x - area.X) / cellWidth));
        int row = Math.Max(0, (int)Math.Round((y - area.Y) / cellHeight));
        int columns = Math.Max(1, (int)(area.Width / cellWidth));
        int rows = Math.Max(1, (int)(area.Height / cellHeight));
        return (area.X + Math.Min(column, columns - 1) * cellWidth, area.Y + Math.Min(row, rows - 1) * cellHeight);
    }

    /// <summary>
    /// The first free grid cell, filling columns from the top left like Explorer does. Cells that overlap a fence or an
    /// icon are taken. When the area is full, the first cell is returned.
    /// </summary>
    public static (double X, double Y) FindFreeCell(RectD area, double cellWidth, double cellHeight, IReadOnlyCollection<RectD> taken)
    {
        int columns = Math.Max(1, (int)(area.Width / cellWidth));
        int rows = Math.Max(1, (int)(area.Height / cellHeight));
        for (int column = 0; column < columns; column++)
        {
            for (int row = 0; row < rows; row++)
            {
                var cell = new RectD(area.X + column * cellWidth, area.Y + row * cellHeight, cellWidth, cellHeight);
                // A cell counts as taken only when something covers a fair part of it, so small overlaps do not waste cells.
                var inner = new RectD(cell.X + cellWidth * 0.25, cell.Y + cellHeight * 0.25, cellWidth * 0.5, cellHeight * 0.5);
                if (!taken.Any(rect => rect.IntersectsWith(inner))) return (cell.X, cell.Y);
            }
        }
        return (area.X, area.Y);
    }

    /// <summary>A free spot for a new fence: scans the work area from the right edge, as desktop icons fill from the left.</summary>
    public static RectD FindFreeFenceSpot(RectD area, double width, double height, IReadOnlyCollection<RectD> taken, double margin)
    {
        width = Math.Min(width, area.Width - 2 * margin);
        height = Math.Min(height, area.Height - 2 * margin);
        for (double x = area.Right - margin - width; x >= area.X + margin; x -= 40)
        {
            for (double y = area.Y + margin; y + height <= area.Bottom - margin; y += 40)
            {
                var candidate = new RectD(x, y, width, height);
                var padded = new RectD(x - margin / 2, y - margin / 2, width + margin, height + margin);
                if (!taken.Any(rect => rect.IntersectsWith(padded))) return candidate;
            }
        }
        return new RectD(area.Right - margin - width, area.Y + margin, width, height);
    }
}
