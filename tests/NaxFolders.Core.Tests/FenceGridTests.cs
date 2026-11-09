using NaxFolders.Core.Layout;

internal static class FenceGridTests
{
    private static HashSet<string> Dragged(params string[] ids) => new(ids, StringComparer.OrdinalIgnoreCase);

    private static readonly FenceGrid Grid = new(HeaderHeight: 30, CellWidth: 75, CellHeight: 75, Padding: 8, Origin: (33, 59));

    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("FenceGridTests.cs", "monitor_corner_alignment_survives_grid_sync", "All four work-area corners stay flush while icon slots remain on Explorer's grid.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6, (22, 2), AnchorInset: 22);
            var area = new PixelRect(-1920, -200, 0, 840);
            foreach (int corner in Enumerable.Range(0, 4))
            {
                int x = (corner & 1) != 0 ? area.Right - 544 : area.Left;
                int y = (corner & 2) != 0 ? area.Bottom - 548 : area.Top;
                var fence = new PixelRect(x, y, x + 544, y + 548);
                Check.That(grid.Snap(fence, area) == fence, "sync moved the fence off its corner");
                Check.That(grid.Slots(fence, 4).All(slot => (slot.X - 22) % 76 == 0 && (slot.Y - 2) % 85 == 0), "edge snapping moved icon slots off Explorer's grid");
            }
        }));
        tests.Add(("FenceGridTests.cs", "image_anchor_leaves_room_for_the_label_cell", "Explorer's image anchor is inset from the full label cell, so the first label stays inside the fence.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6, (22, 2), AnchorInset: 22);
            PixelRect fence = grid.Snap(new PixelRect(1000, 200, 1316, 408), new PixelRect(0, 0, 3440, 1392));
            var slots = grid.Slots(fence, 4);
            Check.That(grid.Columns(fence) == 4, "the inset does not consume an extra column");
            Check.That(slots[0].X - grid.AnchorInset == fence.Left + grid.Padding, "the first label cell starts at the left margin");
            Check.That(slots[3].X - grid.AnchorInset + grid.CellWidth == fence.Right - grid.Padding, "the last label cell ends at the right margin");
            Check.That(slots.All(slot => (slot.X - 22) % 76 == 0), "all image anchors stay on Explorer's grid");
            Check.That(grid.SlotAt(fence, slots[2].X, slots[2].Y, 4) == 2, "drop lookup uses the same anchor");
            Check.That(grid.Snap(fence, new PixelRect(0, 0, 3440, 1392)) == fence, "the adjusted snap is stable");
        }));
        tests.Add(("FenceGridTests.cs", "free_positioned_image_anchor_keeps_label_margin", "Without Explorer alignment, the label cell still starts inside the fence.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6, AnchorInset: 22);
            var fence = new PixelRect(100, 100, 416, 400);
            Check.That(grid.Slots(fence, 1)[0].X == 128 && grid.Columns(fence) == 4, "image inset with four full label cells");
        }));
        tests.Add(("FenceGridTests.cs", "slots_fill_rows_below_the_title_bar", "Icons in a fence fill Explorer-sized cells row by row below the title bar, on Explorer's icon grid.", () =>
        {
            var fence = new PixelRect(100, 100, 416, 400);
            IReadOnlyList<(int X, int Y)> slots = Grid.Slots(fence, 5);
            Check.That(Grid.Columns(fence) == 4, $"four columns fit, got {Grid.Columns(fence)}");
            Check.That(slots[0] == (108, 134) && slots[3] == (333, 134) && slots[4] == (108, 209), $"got {string.Join(" ", slots)}");
        }));
        tests.Add(("FenceGridTests.cs", "fence_grows_to_fit_its_icons", "A fence too short for its icons gets the height for all rows, and a tall fence keeps its height.", () =>
        {
            var fence = new PixelRect(0, 0, 316, 100);
            // Three columns fit; the first grid row below the title bar and margin is y = 59, then three rows and half a margin.
            Check.That(Grid.HeightFor(fence, 9) == 59 + 3 * 75 + 4, $"got {Grid.HeightFor(fence, 9)}");
            Check.That(Grid.HeightFor(fence with { Bottom = 500 }, 2) == 500, "a tall fence keeps its height");
        }));
        tests.Add(("FenceGridTests.cs", "slots_lie_on_explorer_grid_so_align_to_grid_keeps_them", "With Explorer's grid starting at 22,2 and cells of 76 by 85, every slot lies on that grid, so Explorer's own snapping never moves an icon onto the title bar.", () =>
        {
            var grid = new FenceGrid(HeaderHeight: 32, CellWidth: 76, CellHeight: 85, Padding: 6, Origin: (22, 2));
            IReadOnlyList<(int X, int Y)> slots = grid.Slots(new PixelRect(1524, 170, 1904, 368), 6);
            Check.That(slots.All(slot => (slot.X - 22) % 76 == 0 && (slot.Y - 2) % 85 == 0), $"off the grid: {string.Join(" ", slots)}");
            Check.That(slots.All(slot => slot.Y >= 170 + 32), "every slot below the title bar");
        }));
        tests.Add(("FenceGridTests.cs", "dropped_fence_snaps_to_grid_with_even_margin", "A fence dropped anywhere snaps so its first icon sits on the grid one margin inside it, and its size holds whole cells.", () =>
        {
            var grid = new FenceGrid(HeaderHeight: 32, CellWidth: 76, CellHeight: 85, Padding: 6, Origin: (22, 2));
            PixelRect snapped = grid.Snap(new PixelRect(1524, 170, 1904, 368), new PixelRect(0, 0, 3440, 1392));
            IReadOnlyList<(int X, int Y)> slots = grid.Slots(snapped, 1);
            Check.That(slots[0].X == snapped.Left + 6 && slots[0].Y == snapped.Top + 32 + 3, $"first slot {slots[0]} in {snapped}");
            Check.That((snapped.Width - 12) % 76 == 0 && (snapped.Height - 38) % 85 == 0, $"size {snapped.Width}x{snapped.Height}");
        }));
        tests.Add(("FenceGridTests.cs", "fence_at_screen_edge_snaps_inside_and_stays", "A fence at the top or right edge snaps one cell inward instead of past the edge, and snapping it again changes nothing.", () =>
        {
            var grid = new FenceGrid(HeaderHeight: 32, CellWidth: 76, CellHeight: 85, Padding: 6, Origin: (22, 2));
            var area = new PixelRect(0, 0, 3440, 1392);
            PixelRect snapped = grid.Snap(new PixelRect(3100, 0, 3440, 200), area);
            Check.That(snapped.Top >= 0 && snapped.Right <= 3440, $"outside the work area: {snapped}");
            Check.That(grid.Snap(snapped, area) == snapped, "snapping twice must give the same rectangle");
        }));
        tests.Add(("FenceGridTests.cs", "without_explorer_grid_fences_are_not_snapped", "When Explorer does not align icons to a grid, fences keep their place and slots start right inside them.", () =>
        {
            var grid = new FenceGrid(HeaderHeight: 32, CellWidth: 76, CellHeight: 85, Padding: 6);
            var fence = new PixelRect(1001, 333, 1381, 600);
            Check.That(grid.Snap(fence, new PixelRect(0, 0, 3440, 1392)) == fence, "the fence must not move");
            Check.That(grid.Slots(fence, 1)[0] == (1007, 368), $"got {grid.Slots(fence, 1)[0]}");
        }));
        tests.Add(("FenceGridTests.cs", "many_icons_dragged_together_all_join", "When the user drags most of the desktop's icons into a fence at once, every one of them joins it.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, [])];
            var before = new Dictionary<string, (int X, int Y)>();
            var after = new Dictionary<string, (int X, int Y)>();
            for (int i = 0; i < 8; i++)
            {
                before[$"i{i}"] = (2000, 100 + i * 85);
                after[$"i{i}"] = i < 5 ? (120 + i % 3 * 75, 150 + i / 3 * 75) : before[$"i{i}"];
            }
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(fences, after, before, Dragged("i0", "i1", "i2", "i3", "i4"), Grid);
            Check.That(changes.Count == 5 && changes.All(c => c.FenceId == id), $"got {changes.Count}");
        }));
        tests.Add(("FenceGridTests.cs", "explorer_sort_never_changes_membership", "When Explorer moves icons by itself (Sort by, auto arrange), no icon joins or leaves a fence, however many moved.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["m1", "m2"])];
            var before = new Dictionary<string, (int X, int Y)>();
            var after = new Dictionary<string, (int X, int Y)>();
            for (int i = 0; i < 10; i++)
            {
                string key = i < 2 ? $"m{i + 1}" : $"loose{i}";
                before[key] = i < 2 ? (108 + i * 75, 134) : (2000, 100 + i * 85);
                after[key] = (22 + i * 76, 2);
            }
            after["loose5"] = (200, 200);
            Check.That(FenceMembership.Compare(fences, after, before, null, Grid).Count == 0, "membership must stay");
        }));
        tests.Add(("FenceGridTests.cs", "icons_explorer_shifts_during_a_drag_keep_their_fence", "When Explorer shifts other icons to make room while one icon is dragged into a fence, only the dragged icon changes fences.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["member"])];
            var before = new Dictionary<string, (int X, int Y)> { ["member"] = (108, 134), ["dragged"] = (2000, 500), ["stranger"] = (2000, 600) };
            var after = new Dictionary<string, (int X, int Y)> { ["member"] = (1500, 134), ["dragged"] = (183, 134), ["stranger"] = (258, 134) };
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(fences, after, before, Dragged("dragged"), Grid);
            Check.That(changes.Count == 1 && changes[0].ItemId == "dragged" && changes[0].FenceId == id, $"got {string.Join(", ", changes)}");
        }));
        tests.Add(("FenceGridTests.cs", "grid_origin_found_from_icon_positions", "Explorer's grid origin is found as the most common icon position modulo the cell size.", () =>
        {
            (int X, int Y)[] positions = [(22, 2), (98, 87), (174, 172), (1390, 512), (500, 333)];
            Check.That(FenceGrid.OriginOf(positions, 76, 85) == (22, 2), $"got {FenceGrid.OriginOf(positions, 76, 85)}");
        }));
        tests.Add(("FenceGridTests.cs", "drop_point_picks_nearest_slot", "An icon dropped between two icons of a fence takes the slot nearest to the drop point.", () =>
        {
            var fence = new PixelRect(100, 100, 416, 400);
            Check.That(Grid.SlotAt(fence, 108 + 75 + 30, 134 + 30, count: 3) == 1, "second slot");
            Check.That(Grid.SlotAt(fence, 108 + 5, 134 + 200, count: 3) == 3, "below everything goes to the end");
        }));
        tests.Add(("FenceGridTests.cs", "icon_dropped_into_fence_joins_it", "An icon dropped into a fence body joins that fence, and an icon dropped on its title bar does not.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["a"])];
            var positions = new Dictionary<string, (int X, int Y)> { ["a"] = (108, 134), ["b"] = (200, 200), ["c"] = (200, 70) };
            var before = new Dictionary<string, (int X, int Y)> { ["a"] = (108, 134), ["b"] = (900, 900), ["c"] = (900, 900) };
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(fences, positions, before, Dragged("b", "c"), Grid);
            Check.That(changes.Count == 1 && changes[0].ItemId == "b" && changes[0].FenceId == id && changes[0].Index == 1, $"got {string.Join(", ", changes)}");
        }));
        tests.Add(("FenceGridTests.cs", "icon_dragged_out_of_fence_leaves_it", "A member icon dragged out onto the free desktop leaves its fence, and one dragged into another fence moves there.", () =>
        {
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();
            FenceArea[] fences =
            [
                new(first, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["a", "b"]),
                new(second, Guid.NewGuid(), new PixelRect(600, 100, 916, 400), false, []),
            ];
            var positions = new Dictionary<string, (int X, int Y)> { ["a"] = (1500, 800), ["b"] = (620, 140) };
            var before = new Dictionary<string, (int X, int Y)> { ["a"] = (108, 134), ["b"] = (183, 134) };
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(fences, positions, before, Dragged("a", "b"), Grid);
            Check.That(changes.Any(c => c.ItemId == "a" && c.FenceId is null), "a left");
            Check.That(changes.Any(c => c.ItemId == "b" && c.FenceId == second), "b moved to the second fence");
        }));
        tests.Add(("FenceGridTests.cs", "select_all_drag_keeps_hidden_rows_of_scrolled_fences", "After Ctrl+A and a drag, icons parked off-screen for a scrolled fence stay members, while the visible icon the user dragged out still leaves.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["seen", "hidden1", "hidden2"])];
            var before = new Dictionary<string, (int X, int Y)> { ["seen"] = (108, 134), ["hidden1"] = (-29967, 59), ["hidden2"] = (-29967, 134) };
            // Explorer moved the whole selection by the same offset.
            var positions = new Dictionary<string, (int X, int Y)> { ["seen"] = (1508, 834), ["hidden1"] = (-28567, 759), ["hidden2"] = (-28567, 834) };
            IReadOnlyList<MembershipChange> changes = FenceMembership.Compare(fences, positions, before, Dragged("seen", "hidden1", "hidden2"), Grid);
            Check.That(changes.Count == 1 && changes[0].ItemId == "seen" && changes[0].FenceId is null, "parked icons left their fence along with the drag");
        }));
        tests.Add(("FenceGridTests.cs", "rolled_up_fence_keeps_its_hidden_icons", "Icons of a rolled-up fence stay members, and icons dropped where its hidden body lies do not join it.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), true, ["a"])];
            var positions = new Dictionary<string, (int X, int Y)> { ["a"] = (108, 134), ["b"] = (200, 200) };
            var before = new Dictionary<string, (int X, int Y)> { ["a"] = (900, 900), ["b"] = (900, 900) };
            Check.That(FenceMembership.Compare(fences, positions, before, Dragged("a", "b"), Grid).Count == 0, "nothing changes");
        }));
        tests.Add(("FenceGridTests.cs", "unmoved_icons_never_change_fences", "At start, and for icons that did not move, membership never changes: members outside are brought back instead of leaving, and icons lying in a fence do not join it.", () =>
        {
            var id = Guid.NewGuid();
            FenceArea[] fences = [new(id, Guid.NewGuid(), new PixelRect(100, 100, 416, 400), false, ["member"])];
            var positions = new Dictionary<string, (int X, int Y)> { ["member"] = (1500, 800), ["stranger"] = (200, 200) };
            Check.That(FenceMembership.Compare(fences, positions, null, Dragged("member", "stranger"), Grid).Count == 0, "no previous reading, no change");
            Check.That(FenceMembership.Compare(fences, positions, positions, Dragged("member", "stranger"), Grid).Count == 0, "unmoved icons, no change");
        }));
    }
}
