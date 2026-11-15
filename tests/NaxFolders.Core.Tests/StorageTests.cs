using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class StorageTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("StorageTests.cs", "save_and_load_keep_fences_rules_and_placements", "A saved layout loads back with its fences, rules, placements and case-insensitive item keys.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            DesktopLayout layout = Sample();
            store.Save(layout);
            LoadResult result = new LayoutStore(store.FilePath).Load();
            Check.That(result.Status == LoadStatus.Loaded, $"status {result.Status}");
            Check.Equal("C:\\Desk\\a.txt", result.Layout.Fences[0].Tabs[0].Items, "items");
            Check.That(result.Layout.Rules.Single().Extensions == "txt", "rule");
            Check.That(result.Layout.Arrangements["k"].Icons.ContainsKey("C:\\DESK\\B.TXT"), "icon keys must ignore case after loading");
            Check.That(result.Layout.KnownItems.ContainsKey("C:\\DESK\\A.TXT"), "known item keys must ignore case after loading");
        })));
        tests.Add(("StorageTests.cs", "second_save_keeps_previous_file_as_backup", "Every save keeps the previous layout file as layout.json.bak.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            DesktopLayout layout = Sample();
            store.Save(layout);
            string first = File.ReadAllText(store.FilePath);
            layout.Fences[0].Tabs[0].Title = "Changed";
            store.Save(layout);
            Check.That(File.ReadAllText(store.BackupPath) == first, "the backup must hold the previous file");
            Check.That(!File.Exists(store.FilePath + ".tmp"), "no temporary file may stay behind");
        })));
        tests.Add(("StorageTests.cs", "save_that_cannot_serialize_leaves_file_unchanged", "A save that fails before writing (an invalid number) leaves the previous layout file byte for byte unchanged.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            DesktopLayout layout = Sample();
            store.Save(layout);
            string before = File.ReadAllText(store.FilePath);
            layout.Arrangements["k"].Fences[layout.Fences[0].Id].X = double.NaN;
            Check.Throws<ArgumentException>(() => store.Save(layout));
            Check.That(File.ReadAllText(store.FilePath) == before, "the file must not change");
        })));
        tests.Add(("StorageTests.cs", "damaged_file_is_copied_and_backup_is_used", "A damaged layout file is copied under its own name and the backup from the previous save is loaded.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            store.Save(Sample());
            store.Save(Sample());
            File.WriteAllText(store.FilePath, "{ \"Fences\": [ broken");
            LoadResult result = new LayoutStore(store.FilePath).Load();
            Check.That(result.Status == LoadStatus.RestoredFromBackup, $"status {result.Status}");
            Check.That(result.Layout.Fences.Count == 1, "the backup's fence is back");
            Check.That(File.ReadAllText(result.DamagedCopyPath!) == "{ \"Fences\": [ broken", "the damaged text is kept");
        })));
        tests.Add(("StorageTests.cs", "repeated_damage_never_overwrites_an_earlier_copy", "Each damaged file gets its own copy, so an earlier copy is never overwritten.", () => WithFolder(folder =>
        {
            string path = Path.Combine(folder, "layout.json");
            File.WriteAllText(path, "not json");
            LoadResult first = new LayoutStore(path).Load();
            File.WriteAllText(path, "null");
            LoadResult second = new LayoutStore(path).Load();
            Check.That(first.Status == LoadStatus.Damaged && second.Status == LoadStatus.Damaged, "both are damaged");
            Check.That(first.DamagedCopyPath != second.DamagedCopyPath, "two different copies");
            Check.That(File.ReadAllText(first.DamagedCopyPath!) == "not json", "the first copy is unchanged");
        })));
        tests.Add(("StorageTests.cs", "locked_layout_is_reported_and_never_overwritten", "A layout file another program holds open is reported as unreadable, and saving is refused so the file is never replaced.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            store.Save(Sample());
            string before = File.ReadAllText(store.FilePath);
            LoadResult result;
            var locked = new LayoutStore(store.FilePath);
            using (new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                result = locked.Load();
            }
            Check.That(result.Status == LoadStatus.Unreadable, $"status {result.Status}");
            Check.That(!locked.Save(new DesktopLayout()), "the save must be refused");
            Check.That(File.ReadAllText(store.FilePath) == before, "the file must not change");
            Check.That(Directory.GetFiles(folder, "layout.damaged-*").Length == 0, "a locked file is not damaged");
        })));
        tests.Add(("StorageTests.cs", "hand_edited_file_with_nulls_and_duplicates_is_repaired", "A hand-edited file with missing lists, invalid values and an item in two fences loads with the item in the first fence only.", () => WithFolder(folder =>
        {
            string path = Path.Combine(folder, "layout.json");
            File.WriteAllText(path, """
                { "Fences": [ { "Tabs": null, "Opacity": 7, "Color": "red" },
                              { "Tabs": [ { "Items": [ "x", "X", null ] } ] },
                              { "Tabs": [ { "Items": [ "x", "y" ], "Kind": "Portal" } ] } ],
                  "Rules": null, "Arrangements": { "k": { "Icons": null, "Fences": null } }, "KnownItems": null }
                """);
            LoadResult result = new LayoutStore(path).Load();
            Check.That(result.Status == LoadStatus.Loaded, $"status {result.Status}");
            Fence[] fences = result.Layout.Fences.ToArray();
            Check.That(fences[0].Tabs.Count == 1 && fences[0].Opacity == 1 && fences[0].Color == FencePalette.Default, "fence 1 repaired");
            Check.Equal("x", fences[1].Tabs[0].Items, "fence 2 keeps x once");
            Check.Equal("y", fences[2].Tabs[0].Items, "fence 3 loses the duplicate");
            Check.That(fences[2].Tabs[0].Kind == TabKind.Items, "a portal without a folder becomes an items tab");
        })));
        tests.Add(("StorageTests.cs", "missing_file_with_backup_loads_backup", "When only the backup exists, it is loaded instead of starting empty.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            store.Save(Sample());
            store.Save(Sample());
            File.Delete(store.FilePath);
            LoadResult result = new LayoutStore(store.FilePath).Load();
            Check.That(result.Status == LoadStatus.RestoredFromBackup && result.Layout.Fences.Count == 1, $"status {result.Status}");
        })));
        tests.Add(("StorageTests.cs", "unreadable_layout_is_read_once_the_lock_is_released", "A layout file that was locked at start loads normally on a later attempt, and saving is allowed again after that.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            store.Save(Sample());
            var later = new LayoutStore(store.FilePath);
            using (new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check.That(later.Load().Status == LoadStatus.Unreadable && later.IsReadOnly, "a locked file was not reported as unreadable");
            }
            LoadResult retry = later.Load();
            Check.That(retry.Status == LoadStatus.Loaded && retry.Layout.Fences.Count == Sample().Fences.Count, $"the retry did not load the layout: {retry.Status}");
            Check.That(!later.IsReadOnly && later.Save(retry.Layout), "saving stayed refused after the layout was read");
        })));
        tests.Add(("StorageTests.cs", "layout_from_a_newer_version_is_kept_before_saving", "A layout file written by a newer version is copied under its own name before this version saves over it, so its extra data survives a downgrade.", () => WithFolder(folder =>
        {
            string path = Path.Combine(folder, "layout.json");
            File.WriteAllText(path, """{ "Version": 7, "FutureSetting": { "Kept": true }, "Fences": [] }""");
            var store = new LayoutStore(path);
            LoadResult result = store.Load();
            Check.That(result.Status == LoadStatus.FromNewerVersion && result.DamagedCopyPath is not null, $"status {result.Status}");
            Check.That(File.ReadAllText(result.DamagedCopyPath!).Contains("FutureSetting"), "the copy does not hold the newer data");
            Check.That(Path.GetFileName(result.DamagedCopyPath!).StartsWith("layout.v7-"), "the copy is not named after the newer version");
            Check.That(store.Save(result.Layout), "the layout could not be saved after the copy was kept");
            Check.That(File.ReadAllText(result.DamagedCopyPath!).Contains("FutureSetting"), "saving changed the kept copy");
        })));
        tests.Add(("StorageTests.cs", "duplicate_fence_and_tab_ids_get_new_ids_on_load", "Two fences or tabs with the same id in a hand-edited file get separate ids, so each keeps its own placement and rules.", () => WithFolder(folder =>
        {
            string path = Path.Combine(folder, "layout.json");
            const string id = "11111111-1111-1111-1111-111111111111", tab = "22222222-2222-2222-2222-222222222222";
            File.WriteAllText(path, $$"""
                { "Fences": [ { "Id": "{{id}}", "Tabs": [ { "Id": "{{tab}}", "Items": [ "a" ] } ] },
                              { "Id": "{{id}}", "Tabs": [ { "Id": "{{tab}}", "Items": [ "b" ] } ] } ] }
                """);
            DesktopLayout layout = new LayoutStore(path).Load().Layout;
            Check.That(layout.Fences.Count == 2 && layout.Fences[0].Id.ToString() == id && layout.Fences[1].Id.ToString() != id, "the duplicate fence kept the first fence's id");
            Check.That(layout.Fences[1].Tabs[0].Id.ToString() != tab && layout.Fences[1].Tabs[0].Items.SequenceEqual(["b"]), "the duplicate tab kept the first tab's id or lost its items");
        })));
    }

    private static DesktopLayout Sample()
    {
        var fence = new Fence { Tabs = [new FenceTab { Title = "Docs", Items = ["C:\\Desk\\a.txt"] }] };
        var layout = new DesktopLayout { Fences = [fence], Rules = [new SortRule { Extensions = "txt", TargetFence = fence.Id }] };
        layout.Arrangements["k"] = new Arrangement
        {
            Fences = { [fence.Id] = new FencePlacement { X = 1, Y = 2 } },
            Icons = { ["C:\\Desk\\b.txt"] = new IconPlacement { X = 3 } },
        };
        layout.KnownItems["C:\\Desk\\a.txt"] = new DateTime(2026, 10, 1);
        return layout;
    }

    private static void WithFolder(Action<string> body)
    {
        string folder = Path.Combine(Path.GetTempPath(), "naxfolders-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            body(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
