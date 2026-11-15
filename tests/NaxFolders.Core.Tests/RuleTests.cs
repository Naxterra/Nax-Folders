using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;

internal static class RuleTests
{
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        DateTime now = new(2026, 10, 27);
        tests.Add(("RuleTests.cs", "extension_rule_ignores_case_dots_and_separators", "An extension rule matches regardless of case, leading dots or stars, and of the separator used.", () =>
        {
            var rule = new SortRule { Extensions = ".JPG, *.png;gif" };
            Check.That(SortRules.Matches(rule, Check.File("a.jpg"), now), "jpg");
            Check.That(SortRules.Matches(rule, Check.File("b.PNG"), now), "png");
            Check.That(SortRules.Matches(rule, Check.File("c.gif"), now), "gif");
            Check.That(!SortRules.Matches(rule, Check.File("d.jpeg"), now), "jpeg is another extension");
        }));
        tests.Add(("RuleTests.cs", "name_pattern_matches_wildcards_not_regex", "A name pattern uses * and ? as wildcards and treats other characters, such as brackets and dots, literally.", () =>
        {
            var rule = new SortRule { NamePattern = "invoice*; [draft]?.txt" };
            Check.That(SortRules.Matches(rule, Check.File("Invoice 2026.pdf"), now), "invoice prefix");
            Check.That(SortRules.Matches(rule, Check.File("[draft]1.txt"), now), "literal brackets");
            Check.That(!SortRules.Matches(rule, Check.File("d1.txt"), now), "brackets are not a character class");
        }));
        tests.Add(("RuleTests.cs", "all_conditions_must_match", "A rule with an extension, a kind and an age matches only items that meet all three.", () =>
        {
            var rule = new SortRule { Extensions = "zip", Kind = ItemKindFilter.Files, OlderThanDays = 30 };
            Check.That(SortRules.Matches(rule, Check.File("old.zip", now.AddDays(-40)), now), "old zip");
            Check.That(!SortRules.Matches(rule, Check.File("new.zip", now.AddDays(-2)), now), "new zip is too young");
        }));
        tests.Add(("RuleTests.cs", "empty_or_disabled_rule_matches_nothing", "A rule without any condition, or a disabled rule, never moves anything.", () =>
        {
            Check.That(!SortRules.Matches(new SortRule(), Check.File("a.txt"), now), "empty rule");
            Check.That(!SortRules.Matches(new SortRule { Extensions = "txt", Enabled = false }, Check.File("a.txt"), now), "disabled rule");
        }));
        tests.Add(("RuleTests.cs", "virtual_items_are_never_sorted", "Shell items without a file, such as the Recycle Bin, are never moved by a rule.", () =>
        {
            var bin = new DesktopItem("::{645FF040-5081-101B-9F08-00AA002F954E}", "Recycle Bin", ItemKind.Virtual, now);
            Check.That(!SortRules.Matches(new SortRule { NamePattern = "*" }, bin, now), "virtual item");
        }));
        tests.Add(("RuleTests.cs", "shortcut_kind_covers_lnk_and_url_only", "The shortcuts kind matches .lnk and .url files and not other files or folders.", () =>
        {
            var rule = new SortRule { Kind = ItemKindFilter.Shortcuts };
            Check.That(SortRules.Matches(rule, Check.File("Game.lnk"), now), "lnk");
            Check.That(SortRules.Matches(rule, Check.File("Site.url"), now), "url");
            Check.That(!SortRules.Matches(rule, Check.File("tool.exe"), now), "exe");
            Check.That(!SortRules.Matches(rule, Check.Folder("Stuff"), now), "folder");
        }));
        tests.Add(("RuleTests.cs", "first_matching_rule_with_existing_target_wins", "The first matching rule decides, and a rule whose fence was deleted is skipped.", () =>
        {
            var fence = new Fence { Tabs = [new FenceTab { Title = "Docs" }] };
            var layout = new DesktopLayout { Fences = [fence] };
            layout.Rules.Add(new SortRule { Extensions = "pdf", TargetFence = Guid.NewGuid() });
            layout.Rules.Add(new SortRule { Extensions = "pdf", TargetFence = fence.Id, TargetTab = Guid.NewGuid() });
            var target = SortRules.FindTarget(layout, Check.File("a.pdf"), now);
            Check.That(target?.Tab == fence.Tabs[0], "the second rule places the item in the fence's first items tab");
        }));
        tests.Add(("RuleTests.cs", "many_star_patterns_and_huge_ages_never_throw_or_stall", "A name pattern with many stars is checked at once without a timeout, a huge age from a hand-edited file matches nothing without an error, and wildcards still match as before.", () =>
        {
            string pattern = string.Concat(Enumerable.Repeat("*a", 30)) + "*b";
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Check.That(!SortRules.WildcardMatch(pattern, new string('a', 200)), "a text without b matched");
            Check.That(watch.ElapsedMilliseconds < 100, $"the pattern took {watch.ElapsedMilliseconds} ms");
            Check.That(SortRules.WildcardMatch("Invoice*.PDF", "invoice 2026.pdf") && SortRules.WildcardMatch("a?c*", "ABCdef") && SortRules.WildcardMatch("*", ""), "a wildcard stopped matching");
            Check.That(!SortRules.WildcardMatch("a?c", "ac") && !SortRules.WildcardMatch("*.txt", "notes.txt.bak"), "a wildcard matched too much");
            var old = new SortRule { OlderThanDays = int.MaxValue };
            Check.That(!SortRules.Matches(old, Check.File("a.txt"), now), "a huge age matched a file");
            var layout = new DesktopLayout { Fences = [new Fence { Tabs = [new FenceTab()] }] };
            layout.Rules.Add(new SortRule { OlderThanDays = int.MaxValue, TargetFence = layout.Fences[0].Id });
            Check.That(SortRules.FindTarget(layout, Check.File("a.txt"), now) is null, "a huge age chose a target");
        }));
    }
}
