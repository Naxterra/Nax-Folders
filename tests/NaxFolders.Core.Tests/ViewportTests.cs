using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class ViewportTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("ViewportTests.cs", "free_frames_keep_equal_cell_margins_at_both_monitor_edges", "Apps and Games retain their cell spacing while extra frame space is removed without losing monitor-edge alignment.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6, AnchorInset: 22);
            var area = new PixelRect(0, 0, 3440, 1392);
            PixelRect apps = FenceViewport.FitSize(grid, new(0, 0, 582, 557), 37, area);
            PixelRect games = FenceViewport.FitSize(grid, new(2820, 0, 3440, 463), 39, area);
            Check.That(apps == new PixelRect(0, 0, 544, 548) && games == new PixelRect(2820, 0, 3440, 463), "frames did not keep complete cells and anchored edges");
            foreach (var (rect, count) in new[] { (apps, 37), (games, 39) })
            {
                var view = FenceViewport.Create(grid, rect, count, 0);
                Check.That(view.Left - grid.AnchorInset - rect.Left == 6 && rect.Right - (view.Left - grid.AnchorInset + view.Columns * grid.CellWidth) == 6, "horizontal cell margins differ");
                Check.That(view.Top - rect.Top - grid.HeaderHeight == 3 && rect.Bottom - (view.Top + view.Rows * grid.CellHeight) == 3, "vertical cell margins differ");
                Check.That(FenceViewport.FitSize(grid, rect, count, area) == rect, "fitting again changed the frame");
            }
        }));
        tests.Add(("ViewportTests.cs", "fitted_scroll_frames_reserve_a_separate_gutter", "Overflow frames keep full cells, equal padding and a scrollbar gutter, including minimum sizes and bottom-right anchoring.", () =>
        {
            foreach (int cell in new[] { 16, 76, 128 })
            {
                var grid = new FenceGrid(32, cell, cell, 6);
                var area = new PixelRect(-1920, -200, 0, 840);
                var rect = FenceViewport.FitSize(grid, new(-300, 600, 0, 840), 500, area);
                var view = FenceViewport.Create(grid, rect, 500, 999);
                Check.That(rect.Right == 0 && rect.Bottom == 840 && view.CanScroll, "anchored overflow frame moved or lost scrolling");
                Check.That(rect.Width == view.Columns * cell + 12 + FenceViewport.ScrollbarWidth && rect.Height == view.Rows * cell + 38, "partial cells or inconsistent padding remain");
                Check.That(FenceViewport.FitSize(grid, rect, 500, area) == rect, "scroll gutter fitting is not stable");
                var minimum = FenceViewport.FitSize(grid, new(0, 0, 30, 30), 500, new(0, 0, 1920, 1080));
                Check.That(minimum.Width >= 120 && minimum.Height >= 60, "fitting fights the minimum placement size");
            }
        }));
        tests.Add(("ViewportTests.cs", "overflow_rows_remain_distinct_and_reachable", "Every overflow item has its own position and becomes visible while scrolling; no last-slot stacking.", () =>
        {
            var grid = new FenceGrid(32, 75, 75, 6);
            var rect = new PixelRect(0, 0, 240, 190);
            var reached = new HashSet<int>();
            var first = FenceViewport.Create(grid, rect, 19, 0);
            Check.That(first.Columns == 2 && first.Rows == 2 && first.MaxFirstRow == 8, "viewport dimensions or scrollbar gutter changed");
            for (int row = 0; row <= first.MaxFirstRow; row++)
            {
                var view = FenceViewport.Create(grid, rect, 19, row);
                var positions = Enumerable.Range(0, 19).Select(i => view.Position(grid, i, i)).ToArray();
                Check.That(positions.Distinct().Count() == 19, "overflow items share a physical position");
                foreach (int i in Enumerable.Range(0, 19).Where(view.IsVisible))
                {
                    Check.That(rect.Contains(positions[i].X, positions[i].Y) && positions[i].Y + grid.CellHeight <= rect.Bottom, "visible item left the viewport");
                    reached.Add(i);
                }
                Check.That(Enumerable.Range(0, 19).Where(i => !view.IsVisible(i)).All(i => FenceViewport.IsParked(positions[i])), "an offscreen row can intercept a desktop click");
            }
            Check.That(reached.Count == 19, "some content cannot be reached");
        }));
        tests.Add(("ViewportTests.cs", "resize_and_removal_clamp_saved_scroll", "Growing the viewport or removing items clamps the bottom offset without changing order.", () =>
        {
            var grid = new FenceGrid(32, 75, 75, 6);
            var rect = new PixelRect(-240, -100, 0, 90);
            var bottom = FenceViewport.Create(grid, rect, 19, int.MaxValue);
            Check.That(bottom.FirstRow == bottom.MaxFirstRow, "bottom offset escaped its range");
            var larger = FenceViewport.Create(grid, rect with { Bottom = 1000 }, 19, bottom.FirstRow);
            Check.That(larger.FirstRow == 0 && !larger.CanScroll, "growing did not remove the stale offset");
            Check.That(FenceViewport.Create(grid, rect, 1, bottom.FirstRow).FirstRow == 0, "removal left an empty page");
        }));
        tests.Add(("ViewportTests.cs", "drop_into_scrolled_fence_uses_content_index", "A drop into the first visible cell of row three inserts at content index six.", () =>
        {
            var grid = new FenceGrid(32, 75, 75, 6);
            var rect = new PixelRect(0, 0, 240, 190);
            var view = FenceViewport.Create(grid, rect, 19, 3);
            string[] members = Enumerable.Range(0, 19).Select(i => i.ToString()).ToArray();
            var area = new FenceArea(Guid.NewGuid(), Guid.NewGuid(), rect, false, members, 3);
            var previous = new Dictionary<string, (int X, int Y)> { ["new"] = (500, 500) };
            var actual = new Dictionary<string, (int X, int Y)> { ["new"] = (view.Left, view.Top) };
            var changes = FenceMembership.Compare([area], actual, previous, new HashSet<string> { "new" }, grid);
            Check.That(changes.Count == 1 && changes[0].Index == 6, "drop forgot the scrolled rows");
        }));
        tests.Add(("ViewportTests.cs", "scroll_state_survives_storage_and_is_bounded", "Scroll rows survive storage and snapshots while negative or oversized values are normalized.", () =>
        {
            var layout = new DesktopLayout(); var id = Guid.NewGuid();
            var arrangement = new Arrangement(); arrangement.Fences[id] = new FencePlacement { ScrollRow = 7 };
            layout.Arrangements["test"] = arrangement;
            var loaded = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            Check.That(loaded.Arrangements["test"].Fences[id].ScrollRow == 7, "saved scroll position was lost");
            arrangement.Fences[id].ScrollRow = -8; LayoutJson.Normalize(layout);
            Check.That(arrangement.Fences[id].ScrollRow == 0, "negative offset was retained");
            arrangement.Fences[id].ScrollRow = int.MaxValue; LayoutJson.Normalize(layout);
            Check.That(arrangement.Fences[id].ScrollRow == 4095, "unbounded offset was retained");
        }));
        tests.Add(("ViewportTests.cs", "aligned_parking_keeps_grid_and_stays_offscreen", "All 4096 parking positions are unique, aligned and outside the desktop, including 512-pixel cells.", () =>
        {
            var grid = new FenceGrid(32, 512, 512, 6, (21, 17));
            var view = FenceViewport.Create(grid, new PixelRect(0, 0, 600, 600), 4096, 0);
            var points = Enumerable.Range(1, 4095).Select(i => view.Position(grid, i, i)).ToArray();
            Check.That(points.Distinct().Count() == points.Length && points.All(FenceViewport.IsParked), "parking overlaps or enters the desktop");
            Check.That(points.All(p => (p.X - 21) % 512 == 0 && (p.Y - 17) % 512 == 0), "parking changed Explorer's grid origin");
        }));
    }
}
