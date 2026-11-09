using System.Text.RegularExpressions;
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
            if (now - item.Modified < TimeSpan.FromDays(rule.OlderThanDays)) return false;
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
            if (!Matches(rule, item, now)) continue;
            Fence? fence = layout.Fences.FirstOrDefault(candidate => candidate.Id == rule.TargetFence);
            FenceTab? tab = fence?.Tabs.FirstOrDefault(candidate => candidate.Id == rule.TargetTab && candidate.Kind == TabKind.Items)
                ?? fence?.Tabs.FirstOrDefault(candidate => candidate.Kind == TabKind.Items);
            if (fence is not null && tab is not null) return (fence, tab);
        }
        return null;
    }

    public static bool WildcardMatch(string pattern, string text)
    {
        string regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }
}
