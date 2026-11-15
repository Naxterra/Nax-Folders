using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class LayoutTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("LayoutTests.cs", "reorder_forward_inside_fence_lands_before_marker", "Dragging an icon forward inside a fence puts it right before the icon the marker stood at.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            LayoutEditor.MoveItemsToTab(layout, ["1"], a.Id, a.Tabs[0].Id, 3);
            Check.Equal("2,3,1", a.Tabs[0].Items, "fence A");
        }));
        tests.Add(("LayoutTests.cs", "reorder_backward_inside_fence_lands_at_marker", "Dragging an icon backward inside a fence puts it where the marker was.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            LayoutEditor.MoveItemsToTab(layout, ["3"], a.Id, a.Tabs[0].Id, 0);
            Check.Equal("3,1,2", a.Tabs[0].Items, "fence A");
        }));
        tests.Add(("LayoutTests.cs", "moving_several_icons_keeps_their_order_and_leaves_source", "Moving several icons into another fence keeps their order and removes them from the source fence only.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            LayoutEditor.MoveItemsToTab(layout, ["1", "3"], b.Id, b.Tabs[0].Id, 1);
            Check.Equal("2", a.Tabs[0].Items, "fence A");
            Check.Equal("4,1,3,5", b.Tabs[0].Items, "fence B");
        }));
        tests.Add(("LayoutTests.cs", "loose_icon_moved_into_fence_loses_its_desktop_position", "A loose icon dragged into a fence no longer keeps a desktop position in any monitor setup.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            layout.Arrangements["one"] = new Arrangement { Icons = { ["x"] = new IconPlacement { X = 5, Y = 5 } } };
            layout.Arrangements["two"] = new Arrangement { Icons = { ["X"] = new IconPlacement { X = 9, Y = 9 } } };
            LayoutEditor.MoveItemsToTab(layout, ["x"], a.Id, a.Tabs[0].Id, 99);
            Check.That(layout.Arrangements.Values.All(arrangement => arrangement.Icons.Count == 0), "loose positions must be gone");
            Check.Equal("1,2,3,x", a.Tabs[0].Items, "fence A");
        }));
        tests.Add(("LayoutTests.cs", "moving_into_portal_tab_is_rejected_and_layout_unchanged", "Putting desktop items into a folder portal tab is rejected and nothing changes.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            var portal = new FenceTab { Kind = TabKind.Portal, FolderPath = @"C:\Data" };
            b.Tabs.Add(portal);
            Check.Throws<ArgumentException>(() => LayoutEditor.MoveItemsToTab(layout, ["1"], b.Id, portal.Id, 0));
            Check.Equal("1,2,3", a.Tabs[0].Items, "fence A");
        }));
        tests.Add(("LayoutTests.cs", "deleting_fence_frees_items_and_disables_its_rules", "Deleting a fence returns its items as loose icons and the rules aimed at it stop matching.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.Rules.Add(new SortRule { Extensions = "txt", TargetFence = a.Id, TargetTab = a.Tabs[0].Id });
            IReadOnlyList<string> freed = LayoutEditor.RemoveFence(layout, a.Id);
            Check.Equal("1,2,3", freed, "freed items");
            Check.That(layout.Fences.Single() == b, "only fence B stays");
            Check.That(SortRules.FindTarget(layout, Check.File("a.txt"), DateTime.Now) is null, "the rule must no longer place items");
        }));
        tests.Add(("LayoutTests.cs", "rename_keeps_fence_position_and_desktop_spot", "Renaming a file keeps its place in the fence, its loose position elsewhere and its history.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            layout.Arrangements["one"] = new Arrangement { Icons = { ["2"] = new IconPlacement { X = 7 } } };
            layout.KnownItems["2"] = new DateTime(2026, 1, 1);
            LayoutEditor.RenameItem(layout, "2", "2b");
            Check.Equal("1,2b,3", a.Tabs[0].Items, "fence A");
            Check.That(layout.Arrangements["one"].Icons["2b"].X == 7, "loose position must follow the rename");
            Check.That(layout.KnownItems.ContainsKey("2b") && !layout.KnownItems.ContainsKey("2"), "history must follow the rename");
        }));
        tests.Add(("LayoutTests.cs", "undo_after_rename_keeps_new_name_and_known_items", "Undoing a layout change made before a rename keeps the renamed item in its fence and keeps items seen since then known.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            layout.KnownItems["2"] = new DateTime(2026, 1, 1);
            DesktopLayout restored = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            LayoutEditor.RenameItem(layout, "2", "2b");
            layout.KnownItems["new"] = new DateTime(2026, 2, 1);
            DateTime now = new(2026, 2, 2);
            LayoutEditor.KeepIdentities(restored, layout.KnownItems, [("2", "2b", false)], now);
            Check.Equal("1,2b,3", restored.Fences.First(fence => fence.Id == a.Id).Tabs[0].Items, "restored fence A");
            Check.That(restored.KnownItems.ContainsKey("2b") && !restored.KnownItems.ContainsKey("2"), "the old name came back");
            Check.That(restored.KnownItems.ContainsKey("new"), "an item seen after the undo point would be sorted again as new");
            // Renaming there and back again ends with the current name.
            DesktopLayout twice = LayoutJson.Deserialize(LayoutJson.Serialize(restored));
            LayoutEditor.KeepIdentities(twice, layout.KnownItems, [("2b", "2c", false), ("2c", "2b", false)], now);
            Check.Equal("1,2b,3", twice.Fences.First(fence => fence.Id == a.Id).Tabs[0].Items, "rename chain");
        }));
        tests.Add(("LayoutTests.cs", "undo_marks_replay_only_renames_made_after_the_restored_state", "Each undo and redo state remembers how many renames came before it, and old renames are no longer needed once no state predates them.", () =>
        {
            var history = new UndoHistory();
            history.Record("before any rename", mark: 0);
            history.Record("after two renames", mark: 2);
            Check.That(history.OldestMark == 0, "the oldest state predates every rename");
            Check.That(history.Undo("now, after three renames", currentMark: 3) == "after two renames" && history.LastMark == 2, "undo lost the rename count of its state");
            Check.That(history.Redo("after two renames", currentMark: 2) == "now, after three renames" && history.LastMark == 3, "redo lost the rename count of its state");
            Check.That(new UndoHistory().OldestMark is null, "an empty history reported a state");
        }));
        tests.Add(("LayoutTests.cs", "rename_onto_a_deleted_files_name_replaces_its_stale_entry", "Renaming b to the name of a deleted file a moves b's own place to the new name and drops the leftover entry, while a save that renames a temporary file over the original keeps the original's place.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.Arrangements["one"] = new Arrangement { Icons = { ["2"] = new IconPlacement { X = 1 }, ["4"] = new IconPlacement { X = 4 } } };
            layout.KnownItems["2"] = new DateTime(2026, 1, 1);
            layout.KnownItems["4"] = new DateTime(2026, 1, 9);
            // "2" was deleted but is still remembered; "4" is renamed to "2".
            LayoutEditor.RenameItem(layout, "4", "2");
            Check.Equal("1,3", a.Tabs[0].Items, "the deleted file's entry stayed in fence A");
            Check.Equal("2,5", b.Tabs[0].Items, "the renamed file lost its own place in fence B");
            Check.That(layout.Arrangements["one"].Icons["2"].X == 4 && layout.KnownItems["2"] == new DateTime(2026, 1, 9), "the deleted file's position or history won over the renamed one");
            // A change of letter case only is still a rename of the same entry.
            b.Tabs[0].Items.Add("note.txt");
            LayoutEditor.RenameItem(layout, "note.txt", "Note.txt");
            Check.Equal("2,5,Note.txt", b.Tabs[0].Items, "a case-only rename removed the item");
            // An editor saves by renaming a temporary file over the original; the original keeps its place, also when a
            // sync already learned about the temporary file and a rule sorted it into a fence.
            layout.Arrangements["one"].Icons["Note.txt"] = new IconPlacement { X = 9 };
            layout.KnownItems["Note.txt"] = new DateTime(2026, 1, 10);
            a.Tabs[0].Items.Add("Note.txt.tmp");
            layout.KnownItems["Note.txt.tmp"] = new DateTime(2026, 1, 11);
            LayoutEditor.RenameItem(layout, "Note.txt.tmp", "Note.txt", replacesExisting: true);
            Check.Equal("2,5,Note.txt", b.Tabs[0].Items, "a save through a temporary file removed the saved file from its fence");
            Check.Equal("1,3", a.Tabs[0].Items, "the temporary file's fence entry stayed behind");
            Check.That(layout.Arrangements["one"].Icons["Note.txt"].X == 9 && layout.KnownItems["Note.txt"] == new DateTime(2026, 1, 10) && !layout.KnownItems.ContainsKey("Note.txt.tmp"),
                "the saved file's position or history was replaced by the temporary file's");
            // A rename from a name the layout never saw onto a deleted file's leftover entry still clears that entry.
            a.Tabs[0].Items.Add("Gone.txt");
            LayoutEditor.RenameItem(layout, "Fresh.txt", "Gone.txt");
            Check.Equal("1,3", a.Tabs[0].Items, "a deleted file's leftover entry kept its fence for a new file");
        }));
        tests.Add(("LayoutTests.cs", "rename_back_and_name_swap_keep_every_files_place", "Renaming a file and straight back, and swapping two names through a temporary name, keep every file in its own fence.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            DesktopNames names = Listed("1", "2", "3", "4", "5");
            DateTime now = new(2026, 6, 1);
            Rename(layout, names, "1", "x", now);
            Rename(layout, names, "x", "1", now);
            Check.Equal("1,2,3", a.Tabs[0].Items, "renaming a file and back threw it out of its fence");
            Rename(layout, names, "2", "t", now);
            Rename(layout, names, "4", "2", now);
            Rename(layout, names, "t", "4", now);
            Check.Equal("1,4,3", a.Tabs[0].Items, "the file first called 2 lost its place in a name swap");
            Check.Equal("2,5", b.Tabs[0].Items, "the file first called 4 lost its place in a name swap");
        }));
        tests.Add(("LayoutTests.cs", "safe_save_keeps_place_without_any_explorer_reading", "When no icon reading exists yet, a save that renames a temporary file over the original still keeps the original in its fence, because the names come from the folder listing.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            DesktopNames names = Listed("1", "2", "3");
            names.Created("2.tmp", new DateTime(2026, 6, 1));
            Rename(layout, names, "2.tmp", "2", new DateTime(2026, 6, 1));
            Check.Equal("1,2,3", a.Tabs[0].Items, "the saved file lost its place");
        }));
        tests.Add(("LayoutTests.cs", "rename_onto_a_name_deleted_since_the_last_reading_keeps_the_renamed_files_place", "A file renamed to the name of a file deleted a moment earlier keeps its own fence, and the deleted file's entry gives way.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            DesktopNames names = Listed("1", "2", "3", "4", "5");
            DateTime now = new(2026, 6, 1);
            Delete(layout, names, "2", now);
            Rename(layout, names, "4", "2", now);
            Check.Equal("1,3", a.Tabs[0].Items, "the deleted file's entry kept its fence");
            Check.Equal("2,5", b.Tabs[0].Items, "the renamed file lost its own place");
        }));
        tests.Add(("LayoutTests.cs", "save_through_a_backup_copy_gives_the_original_its_place_back", "A save that renames the original to a backup, renames a new file to the original name and deletes the backup leaves the file in its fence, but only within the short backup window.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            layout.Arrangements["one"] = new Arrangement();
            DesktopNames names = Listed("1", "2", "3");
            DateTime now = new(2026, 6, 1);
            Rename(layout, names, "2", "~WRL0001.tmp", now);
            names.Created("~WRD0002.tmp", now);
            layout.Arrangements["one"].Icons["~WRD0002.tmp"] = new IconPlacement { X = 7 };
            Rename(layout, names, "~WRD0002.tmp", "2", now);
            Delete(layout, names, "~WRL0001.tmp", now.AddSeconds(1));
            Check.Equal("1,2,3", a.Tabs[0].Items, "the saved file did not get its fence place back");
            Check.That(!layout.Arrangements["one"].Icons.ContainsKey("2"), "the temporary file's loose position stayed on the saved file");
            // A rename followed by a new file and a deletion long after is a user's own work, not a save.
            Rename(layout, names, "3", "old", now);
            names.Created("3", now);
            Delete(layout, names, "old", now + DesktopNames.BackupWindow + TimeSpan.FromSeconds(1));
            Check.Equal("1,2,old", a.Tabs[0].Items, "a deletion outside the backup window moved a place to another file");
        }));
        tests.Add(("LayoutTests.cs", "rename_during_a_folder_listing_keeps_the_renamed_files_place", "A rename handled while the folders are being listed is not judged against a listing that may already show it, so the renamed file keeps its fence, and the finished listing is brought up to date with the events.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            var names = new DesktopNames();
            DateTime now = new(2026, 6, 1);
            long listing = names.BeginListing();
            Check.That(names.Renamed("1", "x", now) is null, "a rename was judged while the folders were still being listed");
            Rename(layout, names, "1", "x", now);
            names.Deleted("3", now);
            // The listing saw the folder after the rename and before the deletion.
            names.CompleteListing(listing, ["x", "2", "3"]);
            Check.Equal("x,2,3", a.Tabs[0].Items, "the renamed file lost its fence place");
            Check.That(names.IsKnown && names.Contains("x") && !names.Contains("1") && !names.Contains("3"), "the listing was not brought up to date with the events since it began");
            // A listing that a newer one replaced, for example after lost events, is ignored.
            long stale = names.BeginListing();
            long current = names.BeginListing();
            names.CompleteListing(stale, ["1"]);
            Check.That(!names.IsKnown, "an outdated listing was taken");
            names.CompleteListing(current, ["x", "2"]);
            Check.That(names.IsKnown && !names.Contains("1"), "the current listing was not taken");
        }));
        tests.Add(("LayoutTests.cs", "deleting_a_file_after_a_name_swap_moves_no_place", "Deleting one of two files whose names were just swapped leaves the other file in its own fence.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            DesktopNames names = Listed("1", "2", "3", "4", "5");
            DateTime now = new(2026, 6, 1);
            Rename(layout, names, "2", "t", now);
            Rename(layout, names, "4", "2", now);
            Rename(layout, names, "t", "4", now);
            Delete(layout, names, "2", now.AddSeconds(1));
            Check.Equal("1,4,3", a.Tabs[0].Items, "the surviving file left its fence");
            Check.Equal("2,5", b.Tabs[0].Items, "the deleted file's entry moved to another file");
        }));
        tests.Add(("LayoutTests.cs", "backup_name_that_was_renamed_again_is_not_restored", "When a backup name was renamed on and a new file under that name is deleted, no place is moved to the original name.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            DesktopNames names = Listed("1", "2", "3");
            DateTime now = new(2026, 6, 1);
            Rename(layout, names, "2", "bak", now);
            Rename(layout, names, "bak", "final", now);
            names.Created("2", now);
            names.Created("bak", now);
            a.Tabs[0].Items.Add("bak");
            Check.That(names.Deleted("bak", now.AddSeconds(1)) is null, "a backup name that moved on was treated as the backup of a save");
        }));
        tests.Add(("LayoutTests.cs", "undo_does_not_bring_back_forgotten_items", "A state restored by undo forgets the items the current layout has already forgotten, so the next sync does not forget them again.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            DateTime now = new(2026, 6, 1);
            layout.KnownItems["1"] = now; layout.KnownItems["2"] = now.AddDays(-60); layout.KnownItems["3"] = now;
            DesktopLayout restored = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            LayoutEditor.ForgetMissingItems(layout, new HashSet<string> { "1", "3", "4", "5" }, now);
            LayoutEditor.KeepIdentities(restored, layout.KnownItems, [], now);
            Check.Equal("1,3", restored.Fences.First(fence => fence.Id == a.Id).Tabs[0].Items, "the forgotten item came back with undo");
            Check.That(!restored.KnownItems.ContainsKey("2") && restored.KnownItems.ContainsKey("1"), "known items were not carried over correctly");
        }));
        tests.Add(("LayoutTests.cs", "fence_drawn_around_icons_takes_only_loose_ones", "A fence drawn around a selection takes the selected loose icons in order, and icons already in another fence stay there.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            var arrangement = new Arrangement { Icons = { ["x"] = new IconPlacement(), ["y"] = new IconPlacement(), ["z"] = new IconPlacement() } };
            layout.Arrangements["one"] = arrangement;
            Fence drawn = LayoutEditor.CreateFenceAround(layout, "Drawn", arrangement, new FencePlacement { X = 10, Y = 20 }, ["y", "1", "x"]);
            Check.Equal("y,x", drawn.Tabs[0].Items, "new fence");
            Check.Equal("1,2,3", a.Tabs[0].Items, "fence A keeps its icon");
            Check.That(!arrangement.Icons.ContainsKey("x") && !arrangement.Icons.ContainsKey("y") && arrangement.Icons.ContainsKey("z"), "only the moved icons lose their loose position");
            Check.That(arrangement.Fences[drawn.Id].X == 10 && arrangement.Fences[drawn.Id].Y == 20, "placed where it was drawn");
        }));
        tests.Add(("LayoutTests.cs", "rename_with_hidden_extension_keeps_the_extension", "Renaming a file whose extension Explorer hides keeps the extension, while shown extensions and folders take the name as typed.", () =>
        {
            Check.That(ItemNames.RenameTarget(@"C:\Desk\invoice.pdf", "invoice", "report", isFolder: false) == "report.pdf", "hidden extension must be kept");
            Check.That(ItemNames.RenameTarget(@"C:\Desk\invoice.pdf", "invoice.pdf", "report.txt", isFolder: false) == "report.txt", "a shown extension is taken as typed");
            Check.That(ItemNames.RenameTarget(@"C:\Desk\Game.lnk", "Game", "Spiel", isFolder: false) == "Spiel.lnk", "a shortcut keeps .lnk");
            Check.That(ItemNames.RenameTarget(@"C:\Desk\v1.2", "v1.2", "v1.3", isFolder: true) == "v1.3", "a folder with a dot is taken as typed");
            Check.That(ItemNames.RenameTarget(@"C:\Desk\README", "README", "NOTES", isFolder: false) == "NOTES", "a file without extension is taken as typed");
        }));
        tests.Add(("LayoutTests.cs", "bigger_icons_stretch_the_grid_and_free_icons_that_no_longer_fit", "Switching to bigger icons moves loose icons apart by the new cell size, and icons pushed off the screen lose their position.", () =>
        {
            MonitorInfo monitor = Check.Monitor(0, 0, 1000, 700, primary: true, taskbar: 0);
            var arrangement = new Arrangement { Monitors = [monitor] };
            arrangement.Icons["a"] = new IconPlacement { Monitor = monitor.Key, X = 6, Y = 6 };
            arrangement.Icons["b"] = new IconPlacement { Monitor = monitor.Key, X = 6, Y = 6 + 90 };
            arrangement.Icons["c"] = new IconPlacement { Monitor = monitor.Key, X = 6, Y = 6 + 6 * 90 };
            var layout = new DesktopLayout();
            layout.Arrangements["one"] = arrangement;
            IReadOnlyList<string> dropped = LayoutEditor.RescaleIconGrid(layout, 80, 90, 128, 140, margin: 6);
            Check.That(arrangement.Icons["a"].Y == 6 && arrangement.Icons["b"].Y == 6 + 140, $"b must move one new cell down, got {arrangement.Icons["b"].Y}");
            Check.Equal("c", dropped, "icons off the screen");
            Check.That(!arrangement.Icons.ContainsKey("c"), "c lost its position");
        }));
        tests.Add(("LayoutTests.cs", "merge_stacks_tabs_and_rules_follow", "Merging a fence into another adds its tabs there, and rules for the merged fence follow their tab.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.Arrangements["one"] = new Arrangement { Fences = { [a.Id] = new FencePlacement(), [b.Id] = new FencePlacement() } };
            var rule = new SortRule { Extensions = "txt", TargetFence = a.Id, TargetTab = a.Tabs[0].Id };
            layout.Rules.Add(rule);
            LayoutEditor.MergeFences(layout, a.Id, b.Id);
            Check.That(layout.Fences.Single() == b && b.Tabs.Count == 2, "B holds both tabs");
            Check.That(b.ActiveTab == 1, "the merged tab is shown");
            Check.That(!layout.Arrangements["one"].Fences.ContainsKey(a.Id), "A's placement is gone");
            Check.That(SortRules.FindTarget(layout, Check.File("x.txt"), DateTime.Now)?.Tab == b.Tabs[1], "the rule targets the moved tab");
        }));
        tests.Add(("LayoutTests.cs", "detach_tab_creates_fence_next_to_original", "Detaching a tab makes a new fence beside the original, with the tab's items and rules.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.Arrangements["one"] = new Arrangement { Fences = { [b.Id] = new FencePlacement { X = 100, Y = 100 } } };
            LayoutEditor.MergeFences(layout, a.Id, b.Id);
            FenceTab moved = b.Tabs[1];
            Fence detached = LayoutEditor.DetachTab(layout, b.Id, moved.Id);
            Check.That(detached.Tabs.Single() == moved && b.Tabs.Count == 1, "tab moved out");
            Check.That(b.ActiveTab == 0, "the original fence shows its remaining tab");
            Check.That(layout.Arrangements["one"].Fences[detached.Id].X == 124, "placed next to the original");
        }));
        tests.Add(("LayoutTests.cs", "new_item_is_sorted_by_rule_once_and_can_be_moved_out", "A new desktop item goes into its rule's fence once, and stays loose after the user moves it out.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            layout.Rules.Add(new SortRule { Extensions = "pdf", TargetFence = a.Id, TargetTab = a.Tabs[0].Id });
            DesktopItem pdf = Check.File("invoice.pdf");
            LayoutEditor.RegisterItems(layout, [pdf], DateTime.Now);
            Check.Equal("1,2,3," + pdf.Id, a.Tabs[0].Items, "rule placed the item");
            var arrangement = new Arrangement();
            layout.Arrangements["one"] = arrangement;
            LayoutEditor.MakeLoose(layout, arrangement, new Dictionary<string, IconPlacement> { [pdf.Id] = new() });
            LayoutEditor.RegisterItems(layout, [pdf], DateTime.Now);
            Check.Equal("1,2,3", a.Tabs[0].Items, "a known item is not sorted again");
        }));
        tests.Add(("LayoutTests.cs", "sort_now_moves_only_loose_icons", "Sorting the desktop by rules moves loose icons and leaves icons the user put into fences alone.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.Rules.Add(new SortRule { NamePattern = "*", TargetFence = b.Id, TargetTab = b.Tabs[0].Id });
            DesktopItem loose = Check.File("loose.txt");
            var arrangement = new Arrangement { Icons = { [loose.Id] = new IconPlacement() } };
            layout.Arrangements["one"] = arrangement;
            DesktopItem inA = new("1", "1", ItemKind.File, DateTime.Now);
            IReadOnlyList<string> moved = LayoutEditor.SortLooseItems(layout, [loose, inA], DateTime.Now);
            Check.Equal(loose.Id, moved, "moved items");
            Check.Equal("1,2,3", a.Tabs[0].Items, "fence A untouched");
            Check.That(arrangement.Icons.Count == 0, "the loose position is gone");
        }));
        tests.Add(("LayoutTests.cs", "item_missing_for_a_day_keeps_its_fence_place", "An item that vanished for a day (for example during a sync) is not forgotten and returns to its fence.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out _);
            var now = new DateTime(2026, 10, 27);
            layout.KnownItems["2"] = now.AddDays(-1);
            layout.KnownItems["3"] = now.AddDays(-31);
            int forgotten = LayoutEditor.ForgetMissingItems(layout, new HashSet<string> { "1" }, now);
            Check.That(forgotten == 1, $"one item is forgotten, not {forgotten}");
            Check.Equal("1,2", a.Tabs[0].Items, "fence A");
        }));
        tests.Add(("LayoutTests.cs", "undo_and_redo_restore_exact_states", "Undo returns the layout before the last change, and redo brings the change back.", () =>
        {
            var history = new UndoHistory(capacity: 2);
            history.Record("s1");
            history.Record("s2");
            history.Record("s3");
            Check.That(history.Undo("s4") == "s3", "first undo");
            Check.That(history.Undo("s3") == "s2", "second undo");
            Check.That(history.Undo("s2") is null, "capacity of two drops the oldest state");
            Check.That(history.Redo("s2") == "s3", "redo");
            history.Record("s3");
            Check.That(!history.CanRedo, "a new change clears redo");
        }));
        tests.Add(("LayoutTests.cs", "snapshot_restore_brings_back_fences_and_drops_double_placement", "Restoring a snapshot brings back its fences, and items in those fences lose their loose desktop positions.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            var current = new Arrangement { Fences = { [a.Id] = new FencePlacement { X = 10 }, [b.Id] = new FencePlacement { X = 400 } } };
            layout.Arrangements["one"] = current;
            LayoutSnapshot snapshot = LayoutEditor.SaveSnapshot(layout, "Work", current, DateTime.Now);
            LayoutEditor.RemoveFence(layout, a.Id);
            current.Icons["2"] = new IconPlacement();
            LayoutEditor.RestoreSnapshot(layout, snapshot, "one", LayoutJson.Clone(snapshot.Arrangement));
            Check.That(layout.Fences.Count == 2, "both fences are back");
            Check.Equal("1,2,3", layout.Fences.Single(fence => fence.Id == a.Id).Tabs[0].Items, "fence A");
            Check.That(!layout.Arrangements["one"].Icons.ContainsKey("2"), "item 2 is in a fence again, not loose");
            Check.That(layout.Arrangements["one"].Fences[a.Id].X == 10, "placement restored");
        }));
        tests.Add(("LayoutTests.cs", "starter_fences_only_for_categories_present", "Organizing the desktop creates fences only for kinds of items that are on it and moves those items in.", () =>
        {
            var layout = new DesktopLayout();
            DesktopItem[] items = [Check.File("Game.lnk"), Check.File("photo.JPG"), Check.Folder("Projects")];
            IReadOnlyList<Fence> created = StarterFences.Create(layout, items, category => category.ToString(), DateTime.Now);
            Check.Equal("Programs,Folders,Pictures", created.Select(fence => fence.Title), "created fences");
            Check.Equal(items[1].Id, created[2].Tabs[0].Items, "Pictures fence");
            IReadOnlyList<Fence> again = StarterFences.Create(layout, items, category => category.ToString(), DateTime.Now);
            Check.That(again.Count == 0, "running it again does not duplicate fences");
        }));
        tests.Add(("LayoutTests.cs", "sort_tab_by_name_puts_folders_first", "Sorting a fence by name lists folders first and then the files alphabetically.", () =>
        {
            DesktopItem[] items = [Check.File("b.txt"), Check.Folder("Zeta"), Check.File("A.txt")];
            var tab = new FenceTab { Items = items.Select(item => item.Id).ToList() };
            LayoutEditor.SortTab(tab, items.ToDictionary(item => item.Id), ItemOrder.Name, StringComparer.CurrentCultureIgnoreCase);
            Check.Equal($"{items[1].Id},{items[2].Id},{items[0].Id}", tab.Items, "sorted");
        }));
        tests.Add(("LayoutTests.cs", "sort_order_survives_a_restart_and_sorts_new_items_in", "A fence sorted by name keeps that order after the layout is saved and loaded again, and a new item added at the end takes its sorted place.", () =>
        {
            DesktopItem[] items = [Check.File("b.txt"), Check.File("d.txt"), Check.File("a.txt")];
            var fence = new Fence { Tabs = [new FenceTab { Title = "A", Items = items.Select(item => item.Id).ToList() }] };
            var layout = new DesktopLayout { Fences = [fence] };
            LayoutEditor.SortTab(fence.Tabs[0], items.ToDictionary(item => item.Id), ItemOrder.Name, StringComparer.CurrentCultureIgnoreCase);
            DesktopLayout restarted = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            FenceTab tab = restarted.Fences[0].Tabs[0];
            Check.That(tab.Order == ItemOrder.Name, "the sort choice was not saved");
            DesktopItem added = Check.File("c.txt");
            tab.Items.Add(added.Id);
            var all = items.Append(added).ToDictionary(item => item.Id);
            Check.That(LayoutEditor.KeepSortOrders(restarted, all, StringComparer.CurrentCultureIgnoreCase), "sorting the new item in reported no change");
            Check.Equal($"{items[2].Id},{items[0].Id},{added.Id},{items[1].Id}", tab.Items, "the new item did not take its sorted place");
            Check.That(!LayoutEditor.KeepSortOrders(restarted, all, StringComparer.CurrentCultureIgnoreCase), "an already sorted fence reported a change");
        }));
        tests.Add(("LayoutTests.cs", "icons_arriving_in_a_sorted_fence_keep_its_order_but_rearranging_makes_it_manual", "Dropping icons from another fence into a sorted fence, or sorting new apps into it, keeps the sort choice, while rearranging icons inside it switches it to manual order.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            a.Tabs[0].Order = ItemOrder.Name;
            LayoutEditor.ApplyMembershipChanges(layout, [new MembershipChange("4", a.Id, a.Tabs[0].Id, 0)]);
            Check.That(a.Tabs[0].Order == ItemOrder.Name, "an icon dropped in from another fence ended the sort order");
            LayoutEditor.MoveItemsToTab(layout, ["5"], a.Id, a.Tabs[0].Id, a.Tabs[0].Items.Count);
            Check.That(a.Tabs[0].Order == ItemOrder.Name, "items sorted in from elsewhere ended the sort order");
            LayoutEditor.ApplyMembershipChanges(layout, [new MembershipChange("1", a.Id, a.Tabs[0].Id, 3)]);
            Check.That(a.Tabs[0].Order == ItemOrder.Manual, "rearranging icons inside the fence kept the sort order");
            b.Tabs[0].Order = ItemOrder.Type;
            b.Tabs[0].Items.Add("6");
            LayoutEditor.MoveItemsToTab(layout, ["6"], b.Id, b.Tabs[0].Id, 0);
            Check.That(b.Tabs[0].Order == ItemOrder.Manual, "moving an icon within its own fence kept the sort order");
        }));
        tests.Add(("LayoutTests.cs", "delete_then_rename_save_keeps_the_files_place", "A program that saves by deleting the original and renaming a new temporary file to its name leaves the file in its fence with its history, while an older file renamed onto a deleted name keeps its own place.", () =>
        {
            DesktopLayout layout = TwoFences(out Fence a, out Fence b);
            layout.KnownItems["2"] = new DateTime(2026, 1, 1);
            DesktopNames names = Listed("1", "2", "3", "4", "5");
            DateTime now = new(2026, 6, 1);
            names.Created("2.tmp", now);
            Delete(layout, names, "2", now);
            Rename(layout, names, "2.tmp", "2", now);
            Check.Equal("1,2,3", a.Tabs[0].Items, "the saved file lost its fence place");
            Check.That(layout.KnownItems.ContainsKey("2") && !layout.KnownItems.ContainsKey("2.tmp"), "the saved file lost its history");
            // Long after the deletion the name is free again, and an existing file renamed onto it keeps its own place.
            Delete(layout, names, "3", now);
            Rename(layout, names, "4", "3", now + DesktopNames.BackupWindow + TimeSpan.FromSeconds(1));
            Check.Equal("1,2", a.Tabs[0].Items, "the deleted file's entry kept its place for another file");
            Check.Equal("3,5", b.Tabs[0].Items, "the renamed file lost its own place");
        }));
    }

    // These two do what the controller's folder watcher does for each event.
    private static void Rename(DesktopLayout layout, DesktopNames names, string oldId, string newId, DateTime at) =>
        LayoutEditor.RenameItem(layout, oldId, newId, names.Renamed(oldId, newId, at) ?? LayoutEditor.HasPlace(layout, newId));

    private static DesktopNames Listed(params string[] ids)
    {
        var names = new DesktopNames();
        names.CompleteListing(names.BeginListing(), ids);
        return names;
    }

    private static void Delete(DesktopLayout layout, DesktopNames names, string id, DateTime at)
    {
        if (names.Deleted(id, at) is { } restore && LayoutEditor.HasPlace(layout, restore.OldId)) LayoutEditor.RenameItem(layout, restore.OldId, restore.NewId, false);
    }

    private static DesktopLayout TwoFences(out Fence a, out Fence b)
    {
        a = new Fence { Tabs = [new FenceTab { Title = "A", Items = ["1", "2", "3"] }] };
        b = new Fence { Tabs = [new FenceTab { Title = "B", Items = ["4", "5"] }] };
        return new DesktopLayout { Fences = [a, b] };
    }
}
