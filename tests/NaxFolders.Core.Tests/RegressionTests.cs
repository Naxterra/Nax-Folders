using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class RegressionTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        tests.Add(("RegressionTests.cs", "case_collisions_in_item_keys_keep_layout", "Case variants in saved item keys load without losing fences, keep the latest sighting and the first icon placement in layouts and snapshots.", () =>
        {
            DesktopLayout layout = LayoutJson.Deserialize("""
                { "Fences": [{ "Tabs": [{ "Title": "Keep me" }] }],
                  "KnownItems": { "a": "2026-01-01T00:00:00", "A": "2026-10-01T00:00:00" },
                  "Arrangements": { "k": { "Icons": { "a": { "X": 10 }, "A": { "X": 20 } } } },
                  "Snapshots": [{ "Arrangement": { "Icons": { "b": { "X": 30 }, "B": { "X": 40 } } } }] }
                """);
            Check.That(layout.Fences.Single().Title == "Keep me", "fences survive normalization");
            Check.That(layout.KnownItems.Count == 1 && layout.KnownItems["A"] == new DateTime(2026, 10, 1), "latest sighting wins");
            Check.That(layout.Arrangements["k"].Icons.Count == 1 && layout.Arrangements["k"].Icons["A"].X == 10, "first loose placement wins");
            Check.That(layout.Snapshots[0].Arrangement.Icons.Count == 1 && layout.Snapshots[0].Arrangement.Icons["B"].X == 30, "snapshot keys are repaired too");
        }));
        tests.Add(("RegressionTests.cs", "null_rule_text_is_safe_after_loading", "Null rule text from a hand-edited layout becomes empty text and does not interrupt sorting.", () =>
        {
            DesktopLayout layout = LayoutJson.Deserialize("""{ "Rules": [{ "Name": null, "Extensions": null, "NamePattern": null }] }""");
            SortRule rule = layout.Rules.Single();
            Check.That(rule.Name == "" && rule.Extensions == "" && rule.NamePattern == "", "rule strings are normalized");
            Check.That(!SortRules.Matches(rule, Check.File("a.txt"), DateTime.Now), "an empty rule matches nothing");
        }));
        tests.Add(("RegressionTests.cs", "first_save_after_recovery_keeps_good_backup", "Saving a layout recovered from backup preserves that usable backup, and the next ordinary save resumes backup rotation.", () => WithFolder(folder =>
        {
            string path = Path.Combine(folder, "layout.json");
            string good = LayoutJson.Serialize(Sample("Backup"));
            File.WriteAllText(path, "broken");
            File.WriteAllText(path + ".bak", good);
            var store = new LayoutStore(path);
            LoadResult loaded = store.Load();
            Check.That(loaded.Status == LoadStatus.RestoredFromBackup, "backup is recovered");
            // A failed serialization must not consume the recovery state.
            loaded.Layout.Fences[0].Opacity = double.NaN;
            Check.Throws<ArgumentException>(() => store.Save(loaded.Layout));
            loaded.Layout.Fences[0].Opacity = 0.75;
            loaded.Layout.Fences[0].CurrentTab.Title = "Recovered";
            store.Save(loaded.Layout);
            Check.That(File.ReadAllText(store.BackupPath) == good, "the corrupt main must not replace the good backup");
            string recovered = File.ReadAllText(path);
            loaded.Layout.Fences[0].CurrentTab.Title = "Next";
            store.Save(loaded.Layout);
            Check.That(File.ReadAllText(store.BackupPath) == recovered, "normal backup rotation resumes");
            Check.That(File.ReadAllText(loaded.DamagedCopyPath!) == "broken", "the corrupt main stays archived");
        })));
        tests.Add(("RegressionTests.cs", "missing_main_with_locked_backup_refuses_saves", "When the main file is missing and the backup is locked, loading reports unreadable and refuses to save even after the lock is released.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            string good = LayoutJson.Serialize(Sample("Backup"));
            File.WriteAllText(store.BackupPath, good);
            using (new FileStream(store.BackupPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check.That(store.Load().Status == LoadStatus.Unreadable, "a locked backup is not a new layout");
            }
            Check.That(store.IsReadOnly && !store.Save(new DesktopLayout()), "unread data must never be saved over");
            Check.That(!File.Exists(store.FilePath) && File.ReadAllText(store.BackupPath) == good, "both paths remain unchanged");
        })));
        tests.Add(("RegressionTests.cs", "damaged_main_with_locked_backup_refuses_saves", "A damaged main file does not permit an unreadable backup to be replaced on the next save.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            File.WriteAllText(store.FilePath, "broken main");
            string good = LayoutJson.Serialize(Sample("Backup"));
            File.WriteAllText(store.BackupPath, good);
            using (new FileStream(store.BackupPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check.That(store.Load().Status == LoadStatus.Unreadable, "backup is unreadable");
            }
            Check.That(!store.Save(new DesktopLayout()), "save is refused");
            Check.That(File.ReadAllText(store.FilePath) == "broken main" && File.ReadAllText(store.BackupPath) == good, "neither file changes");
        })));
        tests.Add(("RegressionTests.cs", "missing_main_with_damaged_backup_keeps_damaged_copy", "A damaged backup left without a main file is reported and archived before any later save can replace it.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            File.WriteAllText(store.BackupPath, "broken backup");
            LoadResult loaded = store.Load();
            Check.That(loaded.Status == LoadStatus.Damaged && loaded.DamagedCopyPath is not null, "backup damage is reported with a preserved copy");
            store.Save(Sample("One"));
            store.Save(Sample("Two"));
            Check.That(File.ReadAllText(loaded.DamagedCopyPath!) == "broken backup", "original backup bytes survive subsequent saves");
        })));
        tests.Add(("RegressionTests.cs", "both_damaged_files_are_kept_before_saving", "When both layout files are damaged, both originals survive later backup rotation.", () => WithFolder(folder =>
        {
            var store = new LayoutStore(Path.Combine(folder, "layout.json"));
            File.WriteAllText(store.FilePath, "broken main");
            File.WriteAllText(store.BackupPath, "broken backup");
            Check.That(store.Load().Status == LoadStatus.Damaged, "damage is reported");
            store.Save(Sample("One"));
            store.Save(Sample("Two"));
            string[] preserved = Directory.GetFiles(folder, "*damaged-*.json").Select(File.ReadAllText).ToArray();
            Check.That(preserved.Contains("broken main") && preserved.Contains("broken backup"), "both originals are archived");
        })));
        tests.Add(("RegressionTests.cs", "making_icon_loose_ignores_path_case", "Taking an icon out of a fence works with a differently cased path even when the caller's placement dictionary uses case-sensitive keys.", () =>
        {
            var fence = new Fence { Tabs = [new FenceTab { Items = [@"C:\Desk\a.txt"] }] };
            var layout = new DesktopLayout { Fences = [fence] };
            var arrangement = new Arrangement();
            LayoutEditor.MakeLoose(layout, arrangement, new Dictionary<string, IconPlacement> { [@"C:\DESK\A.TXT"] = new() { X = 42 } });
            Check.That(fence.CurrentTab.Items.Count == 0, "membership is removed regardless of caller comparer");
            Check.That(arrangement.Icons[@"C:\Desk\a.txt"].X == 42, "the loose placement is kept");
        }));
    }

    private static DesktopLayout Sample(string title) => new() { Fences = [new Fence { Tabs = [new FenceTab { Title = title }] }] };

    private static void WithFolder(Action<string> body)
    {
        string folder = Path.Combine(Path.GetTempPath(), "naxfolders-regression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { body(folder); }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
