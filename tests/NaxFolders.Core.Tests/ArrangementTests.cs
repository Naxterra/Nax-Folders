using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;

internal static class ArrangementTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("ArrangementTests.cs", "setup_key_ignores_monitor_order", "The same monitors listed in a different order give the same setup key.", () =>
        {
            MonitorInfo a = Check.Monitor(0, 0, 2560, 1440, primary: true);
            MonitorInfo b = Check.Monitor(2560, 0, 1920, 1080);
            Check.That(MonitorSetup.KeyOf([a, b]) == MonitorSetup.KeyOf([b, a]), "keys differ");
            Check.That(MonitorSetup.KeyOf([a]) != MonitorSetup.KeyOf([a, b]), "a second monitor must change the key");
        }));
        tests.Add(("ArrangementTests.cs", "unplugged_monitor_moves_its_fences_to_primary", "When a secondary monitor is unplugged, its fences move onto the remaining monitor at the same relative position.", () =>
        {
            MonitorInfo primary = Check.Monitor(0, 0, 1920, 1080, primary: true);
            MonitorInfo second = Check.Monitor(1920, 0, 1920, 1080);
            var source = new Arrangement { Monitors = [primary, second] };
            var id = Guid.NewGuid();
            source.Fences[id] = new FencePlacement { Monitor = second.Key, X = 960, Y = 100, Width = 300, Height = 200 };
            Arrangement adapted = MonitorSetup.Adapt(source, [primary]);
            FencePlacement moved = adapted.Fences[id];
            Check.That(moved.Monitor == primary.Key, "on the primary monitor");
            Check.That(moved.X == 960 && moved.Y == 100 && moved.Width == 300, $"same relative position and size, got {moved.X},{moved.Y} {moved.Width}");
        }));
        tests.Add(("ArrangementTests.cs", "resolution_change_scales_position_keeps_size", "A lower resolution scales a fence's position proportionally, keeps its size and keeps it inside the work area.", () =>
        {
            MonitorInfo big = Check.Monitor(0, 0, 3840, 2160, primary: true);
            MonitorInfo small = Check.Monitor(0, 0, 1280, 720, primary: true);
            var id = Guid.NewGuid();
            var source = new Arrangement { Monitors = [big] };
            source.Fences[id] = new FencePlacement { Monitor = big.Key, X = 3400, Y = 1900, Width = 400, Height = 250 };
            FencePlacement moved = MonitorSetup.Adapt(source, [small]).Fences[id];
            RectD work = small.WorkAreaDip;
            Check.That(moved.Width == 400 && moved.Height == 250, "size kept");
            Check.That(moved.X + moved.Width <= work.Right && moved.Y + moved.Height <= work.Bottom, $"inside the work area, got {moved.X},{moved.Y}");
        }));
        tests.Add(("ArrangementTests.cs", "fence_never_ends_up_under_the_taskbar", "A fence placed over the taskbar area is pulled back into the work area.", () =>
        {
            MonitorInfo monitor = Check.Monitor(0, 0, 1920, 1080, primary: true, taskbar: 60);
            FencePlacement clamped = MonitorSetup.ClampFence(new FencePlacement { X = 100, Y = 1000, Width = 300, Height = 200 }, monitor);
            Check.That(clamped.Y + clamped.Height <= 1020, $"bottom at {clamped.Y + clamped.Height}");
        }));
        tests.Add(("ArrangementTests.cs", "movement_and_monitor_clamping_preserve_visible_scroll_row", "Moving a scrolled fence and adapting it to another monitor setup keep its visible page and roll state.", () =>
        {
            MonitorInfo monitor = Check.Monitor(0, 0, 3440, 1440, primary: true);
            var placement = new FencePlacement { Monitor = monitor.Key, X = 100, Y = 100, Width = 544, Height = 214,
                ScrollRow = 4, RolledUp = true };
            for (int move = 0; move < 40; move++)
            {
                placement.X += 100; placement.Y += 50;
                placement = MonitorSetup.ClampFence(placement, monitor);
                Check.That(placement.ScrollRow == 4 && placement.RolledUp, "a placement check reset the visible page or roll state");
            }
            Guid id = Guid.NewGuid();
            var source = new Arrangement { Monitors = [monitor], Fences = { [id] = placement } };
            FencePlacement adapted = MonitorSetup.Adapt(source, [Check.Monitor(0, 0, 1920, 1080, primary: true)]).Fences[id];
            Check.That(adapted.ScrollRow == 4 && adapted.RolledUp, "monitor adaptation reset content state");
        }));
        tests.Add(("ArrangementTests.cs", "fence_bigger_than_screen_is_shrunk", "A fence larger than the work area shrinks to fit it.", () =>
        {
            MonitorInfo monitor = Check.Monitor(0, 0, 1280, 720, primary: true);
            FencePlacement clamped = MonitorSetup.ClampFence(new FencePlacement { X = -50, Y = -50, Width = 5000, Height = 5000 }, monitor);
            Check.That(clamped.X == 0 && clamped.Y == 0 && clamped.Width == 1280 && clamped.Height == 672, $"got {clamped.X},{clamped.Y} {clamped.Width}x{clamped.Height}");
        }));
        tests.Add(("ArrangementTests.cs", "high_dpi_monitor_uses_device_independent_units", "On a monitor scaled to 150 percent, the work area is measured in device independent pixels.", () =>
        {
            MonitorInfo monitor = Check.Monitor(0, 0, 3000, 2000, primary: true, scale: 1.5, taskbar: 72);
            RectD work = monitor.WorkAreaDip;
            Check.That(work.Width == 2000 && Math.Abs(work.Height - 1928 / 1.5) < 0.001, $"got {work.Width}x{work.Height}");
        }));
        tests.Add(("ArrangementTests.cs", "edge_snap_aligns_next_to_neighbor", "A fence dragged close to another snaps beside it with the gap, and a far one does not move.", () =>
        {
            var area = new RectD(0, 0, 1920, 1032);
            var neighbor = new RectD(100, 100, 300, 200);
            RectD snapped = Snapping.SnapMove(new RectD(415, 104, 200, 100), [neighbor], area, threshold: 12, gap: 8);
            Check.That(snapped.X == 408 && snapped.Y == 100, $"got {snapped.X},{snapped.Y}");
            RectD far = Snapping.SnapMove(new RectD(700, 500, 200, 100), [neighbor], area, threshold: 12, gap: 8);
            Check.That(far.X == 700 && far.Y == 500, "a far fence must stay");
        }));
        tests.Add(("ArrangementTests.cs", "free_cell_skips_fences_and_icons_column_by_column", "A new loose icon takes the first free grid cell, filling columns from the top left and skipping fences and icons.", () =>
        {
            var area = new RectD(0, 0, 400, 300);
            RectD[] taken = [new RectD(0, 0, 80, 100), new RectD(0, 100, 80, 100)];
            var (x, y) = Snapping.FindFreeCell(area, 80, 100, taken);
            Check.That(x == 0 && y == 200, $"got {x},{y}");
            var (x2, y2) = Snapping.FindFreeCell(area, 80, 100, [.. taken, new RectD(0, 200, 400, 100)]);
            Check.That(x2 == 80 && y2 == 0, $"next column, got {x2},{y2}");
        }));
        tests.Add(("ArrangementTests.cs", "new_fence_spot_avoids_existing_fences", "A new fence is placed where it overlaps no existing fence.", () =>
        {
            var area = new RectD(0, 0, 1920, 1032);
            RectD existing = new(1580, 20, 320, 400);
            RectD spot = Snapping.FindFreeFenceSpot(area, 320, 220, [existing], margin: 20);
            Check.That(!spot.IntersectsWith(existing), $"overlaps at {spot}");
            Check.That(spot.Right <= area.Right && spot.Bottom <= area.Bottom, "inside the area");
        }));
    }
}
