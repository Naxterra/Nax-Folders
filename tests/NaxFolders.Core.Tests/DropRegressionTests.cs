using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class DropRegressionTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        void Add(string name, string scenario, Action body) => tests.Add(("DropRegressionTests.cs", name, scenario, body));
        Add("drop_uses_icon_anchor_once", "A drop exactly on the second slot inserts at slot one, without counting the half-cell twice.", () =>
        {
            var (layout, fence, tab, grid, rect) = Sample("a,b,c");
            var before = new Dictionary<string, (int X, int Y)> { ["x"] = (900, 500) };
            var after = new Dictionary<string, (int X, int Y)> { ["x"] = grid.Slots(rect, 2)[1] };
            var changes = Compare(fence, tab, grid, rect, before, after);
            Check.That(changes.Single().Index == 1, "the icon anchor picks the second slot");
            LayoutEditor.ApplyMembershipChanges(layout, changes);
            Check.Equal("a,x,b,c", tab.Items, "drop order");
        });
        Add("same_fence_reorders_both_directions", "Moving the first icon to the third slot and back persists the requested order.", () =>
        {
            var (layout, fence, tab, grid, rect) = Sample("a,b,c,d");
            var slots = grid.Slots(rect, 4);
            var before = new Dictionary<string, (int X, int Y)> { ["a"] = slots[0] };
            var after = new Dictionary<string, (int X, int Y)> { ["a"] = slots[2] };
            LayoutEditor.ApplyMembershipChanges(layout, Compare(fence, tab, grid, rect, before, after));
            Check.Equal("b,c,a,d", tab.Items, "forward drop");
            LayoutEditor.ApplyMembershipChanges(layout, Compare(fence, tab, grid, rect, after, before));
            Check.Equal("a,b,c,d", tab.Items, "backward drop");
        });
        Add("multi_drop_uses_geometry_not_enumeration", "An Explorer enumeration in reverse order still inserts a selected block in reading order.", () =>
        {
            var (layout, fence, tab, grid, rect) = Sample("a,b,c,d");
            var slots = grid.Slots(rect, 4);
            var before = new Dictionary<string, (int X, int Y)> { ["y"] = (900, 600), ["x"] = (900, 500) };
            var after = new Dictionary<string, (int X, int Y)> { ["y"] = slots[2], ["x"] = slots[1] };
            LayoutEditor.ApplyMembershipChanges(layout, Compare(fence, tab, grid, rect, before, after));
            Check.Equal("a,x,y,b,c,d", tab.Items, "whole selection");
        });
        Add("same_fence_selection_moves_as_block", "Removing the whole selection before insertion preserves a forward move across stationary icons.", () =>
        {
            var (layout, fence, tab, grid, rect) = Sample("a,b,c,d,e,f");
            var slots = grid.Slots(rect, 6);
            var before = new Dictionary<string, (int X, int Y)> { ["c"] = slots[2], ["b"] = slots[1] };
            var after = new Dictionary<string, (int X, int Y)> { ["c"] = slots[5], ["b"] = slots[4] };
            LayoutEditor.ApplyMembershipChanges(layout, Compare(fence, tab, grid, rect, before, after));
            Check.Equal("a,d,e,f,b,c", tab.Items, "forward selection");
        });
        Add("invalid_batch_target_is_atomic", "An invalid second destination leaves every original membership and placement intact.", () =>
        {
            var (layout, fence, tab, _, _) = Sample("a,b,c");
            string saved = LayoutJson.Serialize(layout);
            Check.Throws<ArgumentException>(() => LayoutEditor.ApplyMembershipChanges(layout,
                [new("a", fence.Id, tab.Id, 2), new("b", Guid.NewGuid(), Guid.NewGuid(), 0)]));
            Check.That(LayoutJson.Serialize(layout) == saved, "no partial selection removal");
        });
        Add("absent_member_does_not_shift_drop_slot", "A temporarily absent member remains remembered without occupying a visible insertion slot.", () =>
        {
            var (layout, fence, tab, _, _) = Sample("absent,a,b,c");
            LayoutEditor.ApplyMembershipChanges(layout, [new("x", fence.Id, tab.Id, 1)], new HashSet<string>(["a", "b", "c", "x"], StringComparer.OrdinalIgnoreCase));
            Check.Equal("a,x,b,c,absent", tab.Items, "visible order and retained absent item");
        });
        Add("collapsed_body_does_not_cover_drop_target", "The invisible body of a rolled fence does not block a visible fence beneath it.", () =>
        {
            var (_, fence, tab, grid, rect) = Sample("a,b,c");
            var before = new Dictionary<string, (int X, int Y)> { ["x"] = (900, 500) };
            var after = new Dictionary<string, (int X, int Y)> { ["x"] = grid.Slots(rect, 1)[0] };
            var changes = FenceMembership.Compare([new(fence.Id, tab.Id, rect, false, tab.Items), new(Guid.NewGuid(), Guid.NewGuid(), rect, true, [])], after, before, before.Keys.ToHashSet(), grid);
            Check.That(changes.Single().FenceId == fence.Id, "visible fence receives drop");
        });
    }

    private static (DesktopLayout Layout, Fence Fence, FenceTab Tab, FenceGrid Grid, PixelRect Rect) Sample(string items)
    {
        var tab = new FenceTab { Items = items.Split(',').ToList() };
        var fence = new Fence { Tabs = [tab] };
        var layout = new DesktopLayout { Fences = [fence] };
        return (layout, fence, tab, new FenceGrid(30, 75, 75, 8), new PixelRect(100, 100, 566, 500));
    }

    private static IReadOnlyList<MembershipChange> Compare(Fence fence, FenceTab tab, FenceGrid grid, PixelRect rect,
        IReadOnlyDictionary<string, (int X, int Y)> before, IReadOnlyDictionary<string, (int X, int Y)> after) =>
        FenceMembership.Compare([new(fence.Id, tab.Id, rect, false, tab.Items)], after, before, before.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), grid);
}
