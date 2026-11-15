using NaxFolders.Core.Model;

namespace NaxFolders.Core.Layout;

public static class SortRules
{
    private static readonly char[] Separators = [';', ',', ' '];

    /// <summary>True when every condition the rule sets matches the item. A rule without any condition matches nothing.</summary>
    public static bool Matches(SortRule rule, DesktopItem item, DateTime now)
    {
        if (!rule.Enabled) return false;
        if (item.Kind == ItemKind.Virtual) return false;
        bool anyCondition = false;
        if (rule.Category != ItemCategory.None)
        {
            anyCondition = true;
            if (AppCategories.Recognize(item) != rule.Category) return false;
        }

        string[] extensions = rule.Extensions.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (extensions.Length > 0)
        {
            anyCondition = true;
            if (!extensions.Any(extension => string.Equals(extension.TrimStart('*').TrimStart('.'), item.Extension, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        string[] patterns = rule.NamePattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (patterns.Length > 0)
        {
            anyCondition = true;
            string fileName = Path.GetFileName(item.Id);
            if (!patterns.Any(pattern => WildcardMatch(pattern, item.Name) || WildcardMatch(pattern, fileName))) return false;
        }

        if (rule.Kind != ItemKindFilter.Any)
        {
            anyCondition = true;
            bool kindMatches = rule.Kind switch
            {
                ItemKindFilter.Files => item.Kind == ItemKind.File,
                ItemKindFilter.Folders => item.Kind == ItemKind.Folder,
                ItemKindFilter.Shortcuts => item.Kind == ItemKind.Shortcut,
                _ => true,
            };
            if (!kindMatches) return false;
        }

        if (rule.OlderThanDays > 0)
        {
            anyCondition = true;
            // Compared in days, so a huge number from a hand-edited file cannot overflow a time span.
            if ((now - item.Modified).TotalDays < rule.OlderThanDays) return false;
        }

        return anyCondition;
    }

    /// <summary>The first enabled rule whose target tab still exists and whose conditions match, or null.</summary>
    public static (Fence Fence, FenceTab Tab)? FindTarget(DesktopLayout layout, DesktopItem item, DateTime now, bool categoriesOnly = false)
    {
        foreach (SortRule rule in layout.Rules)
        {
            if (categoriesOnly && rule.Category == ItemCategory.None) continue;
            if (!layout.Settings.AutoCategorizeAppsAndGames && rule.Category != ItemCategory.None && layout.Fences.Any(fence => fence.Id == rule.TargetFence && fence.AutoCategory == rule.Category)) continue;
            bool matches;
            try { matches = Matches(rule, item, now); }
            catch (Exception ex) when (ex is ArgumentException or OverflowException or InvalidOperationException) { matches = false; }
            // A rule that cannot be checked is skipped; it must not stop the other rules or the reading of the desktop.
            if (!matches) continue;
            Fence? fence = layout.Fences.FirstOrDefault(candidate => candidate.Id == rule.TargetFence);
            FenceTab? tab = fence?.Tabs.FirstOrDefault(candidate => candidate.Id == rule.TargetTab && candidate.Kind == TabKind.Items)
                ?? fence?.Tabs.FirstOrDefault(candidate => candidate.Kind == TabKind.Items);
            if (fence is not null && tab is not null) return (fence, tab);
        }
        return null;
    }

    /// <summary>
    /// Matches * (any text) and ? (one character), ignoring case. It goes through the text once per star at most, so no
    /// pattern can make it slow or time out, unlike a regular expression with many stars.
    /// </summary>
    public static bool WildcardMatch(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, resume = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || Same(pattern[p], text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; resume = t; }
            else if (star >= 0) { p = star + 1; t = ++resume; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private static bool Same(char a, char b) => a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
}
