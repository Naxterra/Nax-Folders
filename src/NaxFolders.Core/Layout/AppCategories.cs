using System.Text.RegularExpressions;
using NaxFolders.Core.Model;

namespace NaxFolders.Core.Layout;

/// <summary>Local launch metadata, never title keywords or an online service, distinguishes games from applications.</summary>
public static class AppCategories
{
    public static ItemCategory Recognize(DesktopItem item)
    {
        if (item.Kind is ItemKind.Folder or ItemKind.Virtual) return ItemCategory.None;
        string target = item.LaunchTarget.Trim().Trim('"').Replace('/', '\\');
        string uri = item.LaunchTarget.Trim();
        string args = item.LaunchArguments;
        if (Regex.IsMatch(uri, @"^(steam://(?:rungameid|run)/\d+|com\.epicgames\.launcher://apps/[^?]+\?.*action=launch|uplay://launch/|battlenet://(?:game/|(?:\w+/)?launch/)|goggalaxy://(?:launch|openGameView)/)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return ItemCategory.Games;
        string exe = target.Split('\\').LastOrDefault() ?? "";
        if (exe.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(args, @"(?:^|\s)-applaunch\s+\d+(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return ItemCategory.Games;
        if (exe.Equals("GalaxyClient.exe", StringComparison.OrdinalIgnoreCase) && args.Contains("/command=runGame", StringComparison.OrdinalIgnoreCase) && args.Contains("/gameId=", StringComparison.OrdinalIgnoreCase)) return ItemCategory.Games;
        string[] clients = ["steam.exe", "EpicGamesLauncher.exe", "Battle.net.exe", "Battle.net Launcher.exe", "GalaxyClient.exe", "UbisoftConnect.exe", "UbisoftGameLauncher.exe", "EADesktop.exe"];
        if (clients.Contains(exe, StringComparer.OrdinalIgnoreCase)) return ItemCategory.Apps;
        if (target.Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) || target.Contains("\\GOG Games\\", StringComparison.OrdinalIgnoreCase) || target.Contains("\\Games\\", StringComparison.OrdinalIgnoreCase)) return ItemCategory.Games;
        // HTTP bookmarks, document shortcuts and unresolved shortcuts stay where the user put them.
        if (item.Kind == ItemKind.Shortcut)
            return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".com", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("::{4234d49b-0245-4df3-b780-3893943456e1}\\", StringComparison.OrdinalIgnoreCase)
                ? ItemCategory.Apps : ItemCategory.None;
        return item.Extension is "exe" or "com" ? ItemCategory.Apps : ItemCategory.None;
    }

    /// <summary>Creates stable category targets. Explicit separation returns all category fences for placement, and can reorganize assigned icons.</summary>
    public static IReadOnlyList<Fence> Organize(DesktopLayout layout, IEnumerable<DesktopItem> items, Func<ItemCategory, string> title, bool includeAssigned)
    {
        var created = new List<Fence>();
        foreach (var group in items.Select(item => (Item: item, Category: Recognize(item)))
            .Where(pair => pair.Category != ItemCategory.None && (includeAssigned || LayoutEditor.FindItem(layout, pair.Item.Id) is null))
            .GroupBy(pair => pair.Category))
        {
            Fence? fence = layout.Fences.FirstOrDefault(candidate => candidate.AutoCategory == group.Key && candidate.Tabs.Any(tab => tab.Kind == TabKind.Items));
            if (fence is null)
            {
                string[] aliases = group.Key == ItemCategory.Apps ? [title(group.Key), "Apps", "Applications", "Programs", "Programme", "Anwendungen"] : [title(group.Key), "Games", "Spiele"];
                fence = layout.Fences.FirstOrDefault(candidate => candidate.AutoCategory == ItemCategory.None && candidate.Tabs.Count == 1 && candidate.Tabs[0].Kind == TabKind.Items && aliases.Contains(candidate.Title, StringComparer.CurrentCultureIgnoreCase));
                if (fence is not null)
                {
                    fence.AutoCategory = group.Key;
                    // Upgrade the old starter rule, which otherwise catches games before their category rule.
                    foreach (SortRule rule in layout.Rules.Where(rule => rule.TargetFence == fence.Id && rule.Category == ItemCategory.None && rule.Kind == ItemKindFilter.Shortcuts && string.IsNullOrWhiteSpace(rule.Extensions) && string.IsNullOrWhiteSpace(rule.NamePattern) && rule.OlderThanDays == 0)) rule.Category = group.Key;
                }
            }
            if (fence is null)
            {
                fence = new Fence { AutoCategory = group.Key, Color = group.Key == ItemCategory.Games ? "#17121F" : "#101820", Tabs = [new FenceTab { Title = title(group.Key) }] };
                layout.Fences.Add(fence);
                created.Add(fence);
            }
            else if (includeAssigned) created.Add(fence);
            FenceTab tab = fence.Tabs.First(tab => tab.Kind == TabKind.Items);
            if (includeAssigned) tab.Title = title(group.Key);
            if (!layout.Rules.Any(rule => rule.Category == group.Key && rule.TargetFence == fence.Id && rule.TargetTab == tab.Id))
                layout.Rules.Add(new SortRule { Name = title(group.Key), Category = group.Key, TargetFence = fence.Id, TargetTab = tab.Id });
            // Existing memberships are respected by automatic discovery. Explicit separation is one undoable action.
            if (includeAssigned)
                LayoutEditor.MoveItemsToTab(layout, group.Select(pair => pair.Item.Id).ToList(), fence.Id, tab.Id, tab.Items.Count);
        }
        return created;
    }
}
