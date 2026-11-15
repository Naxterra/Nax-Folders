using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

namespace NaxFolders.Core.Layout;

/// <summary>
/// Changes to fence membership and structure. None of them touches a file: removing an item from a fence or deleting a
/// fence only makes its items loose desktop icons again.
/// </summary>
public static class LayoutEditor
{
    /// <summary>Items that have not been seen on the desktop for this long are forgotten.</summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(30);

    public static (Fence Fence, FenceTab Tab)? FindItem(DesktopLayout layout, string itemId)
    {
        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab tab in fence.Tabs)
            {
                if (tab.Kind == TabKind.Items && tab.Items.Contains(itemId, StringComparer.OrdinalIgnoreCase)) return (fence, tab);
            }
        }
        return null;
    }

    public static Fence? FindFence(DesktopLayout layout, Guid fenceId) => layout.Fences.FirstOrDefault(fence => fence.Id == fenceId);

    /// <summary>
    /// Applies one desktop drop as a batch. Destination indexes are final visible slots, not insertion anchors in a list
    /// that is being mutated. Removing the whole selection first also makes forward reordering inside one fence work.
    /// </summary>
    public static void ApplyMembershipChanges(DesktopLayout layout, IReadOnlyList<MembershipChange> changes, ISet<string>? present = null)
    {
        var unique = changes.GroupBy(change => change.ItemId, StringComparer.OrdinalIgnoreCase).Select(group => group.Last()).ToList();
        var groups = unique.Where(change => change.FenceId is not null && change.TabId is not null)
            .GroupBy(change => (Fence: change.FenceId!.Value, Tab: change.TabId!.Value))
            .Select(group => (Tab: FindFence(layout, group.Key.Fence)?.Tabs.FirstOrDefault(tab => tab.Id == group.Key.Tab), Changes: group.OrderBy(change => change.Index).ToList()))
            .ToList();
        // Resolve every target before changing the layout, so an invalid target cannot partially remove a selection.
        if (groups.Any(group => group.Tab is null || group.Tab.Kind != TabKind.Items)) throw new ArgumentException("The target items tab does not exist.", nameof(changes));
        // Rearranging icons inside a sorted tab is the user's own order. Icons that arrive from elsewhere keep the
        // tab's sort order; the caller sorts the tab again.
        var rearranged = groups.Where(group => group.Changes.Any(change => group.Tab!.Items.Contains(change.ItemId, StringComparer.OrdinalIgnoreCase)))
            .Select(group => group.Tab!).ToHashSet();
        RemoveFromFences(layout, unique.Select(change => change.ItemId));
        foreach (var group in groups)
        {
            FenceTab tab = group.Tab!;
            var absent = present is null ? [] : tab.Items.Where(id => !present.Contains(id)).ToList();
            if (present is not null) tab.Items.RemoveAll(id => !present.Contains(id));
            int next = 0;
            foreach (MembershipChange change in group.Changes)
            {
                int at = Math.Clamp(Math.Max(next, change.Index), 0, tab.Items.Count);
                tab.Items.Insert(at, change.ItemId);
                next = at + 1;
                foreach (Arrangement arrangement in layout.Arrangements.Values) arrangement.Icons.Remove(change.ItemId);
            }
            tab.Items.AddRange(absent);
            if (rearranged.Contains(tab)) tab.Order = ItemOrder.Manual;
        }
    }

    /// <summary>
    /// Moves items into a tab before the item that is at <paramref name="insertIndex"/> now (counted before the move), or
    /// to the end. Items keep their order among themselves and leave every other tab and every loose placement.
    /// </summary>
    public static void MoveItemsToTab(DesktopLayout layout, IReadOnlyList<string> itemIds, Guid fenceId, Guid tabId, int insertIndex)
    {
        FenceTab tab = FindFence(layout, fenceId)?.Tabs.FirstOrDefault(candidate => candidate.Id == tabId)
            ?? throw new ArgumentException("The target tab does not exist.", nameof(tabId));
        if (tab.Kind != TabKind.Items) throw new ArgumentException("Only items tabs hold desktop items.", nameof(tabId));

        var moving = new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        // Only rearranging items that are already in the tab makes its order manual; items that arrive keep it sorted.
        bool rearranged = tab.Items.Any(moving.Contains);
        insertIndex = Math.Clamp(insertIndex, 0, tab.Items.Count);
        // The item the drop marker stood before, which stays put, decides the position after the moving items are removed.
        string? anchor = tab.Items.Skip(insertIndex).FirstOrDefault(id => !moving.Contains(id));

        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab other in fence.Tabs) other.Items.RemoveAll(moving.Contains);
        }
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            foreach (string id in moving) arrangement.Icons.Remove(id);
        }

        int at = anchor is null ? tab.Items.Count : tab.Items.FindIndex(id => string.Equals(id, anchor, StringComparison.OrdinalIgnoreCase));
        tab.Items.InsertRange(at, itemIds.Distinct(StringComparer.OrdinalIgnoreCase));
        if (rearranged) tab.Order = ItemOrder.Manual;
    }

    /// <summary>Takes items out of their fences and places them as loose icons in the given arrangement.</summary>
    public static void MakeLoose(DesktopLayout layout, Arrangement arrangement, IReadOnlyDictionary<string, IconPlacement> placements)
    {
        var leaving = placements.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab tab in fence.Tabs) tab.Items.RemoveAll(leaving.Contains);
        }
        foreach (var (id, placement) in placements) arrangement.Icons[id] = placement;
    }

    /// <summary>Takes items out of every fence; they stay where they are on the desktop.</summary>
    public static void RemoveFromFences(DesktopLayout layout, IEnumerable<string> itemIds)
    {
        var leaving = new HashSet<string>(itemIds, StringComparer.OrdinalIgnoreCase);
        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab tab in fence.Tabs) tab.Items.RemoveAll(leaving.Contains);
        }
    }

    /// <summary>
    /// Keeps an item's fence, position and history when its file is renamed. <paramref name="replacesExisting"/> tells
    /// whether a file with the new name was on the desktop until the rename replaced it. That is how many editors save:
    /// they write a temporary file and rename it over the original. The original's place then stays, and whatever the
    /// layout learned about the temporary file is dropped. Otherwise an entry under the new name belongs to a file that is
    /// gone (it is remembered for a month); it gives way, so the renamed item keeps its own place and is never listed twice.
    /// </summary>
    public static void RenameItem(DesktopLayout layout, string oldId, string newId, bool replacesExisting = false)
    {
        if (string.Equals(oldId, newId, StringComparison.Ordinal)) return;
        bool caseOnly = string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase);
        if (replacesExisting && !caseOnly)
        {
            Remove(layout, oldId);
            return;
        }
        if (!caseOnly) Remove(layout, newId);
        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab tab in fence.Tabs)
            {
                int index = tab.Items.FindIndex(id => string.Equals(id, oldId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) tab.Items[index] = newId;
            }
        }
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            if (arrangement.Icons.Remove(oldId, out IconPlacement? placement)) arrangement.Icons[newId] = placement;
        }
        if (layout.KnownItems.Remove(oldId, out DateTime seen)) layout.KnownItems[newId] = seen;
    }

    /// <summary>Tells whether the layout keeps the item in a fence or at a loose position.</summary>
    public static bool HasPlace(DesktopLayout layout, string id) =>
        layout.Fences.SelectMany(fence => fence.Tabs).Any(tab => tab.Items.Contains(id, StringComparer.OrdinalIgnoreCase))
        || layout.Arrangements.Values.Any(arrangement => arrangement.Icons.Keys.Contains(id, StringComparer.OrdinalIgnoreCase));

    /// <summary>Removes every trace of an item from the layout: fence tabs, loose positions and history.</summary>
    private static void Remove(DesktopLayout layout, string id)
    {
        foreach (FenceTab tab in layout.Fences.SelectMany(fence => fence.Tabs)) tab.Items.RemoveAll(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));
        foreach (Arrangement arrangement in layout.Arrangements.Values)
            foreach (string key in arrangement.Icons.Keys.Where(key => string.Equals(key, id, StringComparison.OrdinalIgnoreCase)).ToList()) arrangement.Icons.Remove(key);
        layout.KnownItems.Remove(id);
    }

    /// <summary>
    /// Undo and redo restore fences and placements, not which files exist or what they are called now. The caller passes
    /// exactly the renames made after the restored state was taken; they are applied again in order. Every item already
    /// seen stays known, and items the current layout has forgotten stay forgotten, so a restored layout neither drops a
    /// renamed item from its fence, nor sorts known items again as new, nor brings back items that a later sync would
    /// only forget again.
    /// </summary>
    public static void KeepIdentities(DesktopLayout restored, IReadOnlyDictionary<string, DateTime> known, IEnumerable<(string OldId, string NewId, bool ReplacesExisting)> renamesSince, DateTime now)
    {
        foreach (var (oldId, newId, replacesExisting) in renamesSince) RenameItem(restored, oldId, newId, replacesExisting);
        foreach (var (id, seen) in known)
            if (!restored.KnownItems.TryGetValue(id, out DateTime kept) || kept < seen) restored.KnownItems[id] = seen;
        ForgetMissingItems(restored, known.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), now);
    }

    /// <summary>
    /// Stretches every loose icon position to a new grid cell size, measured from the icon area's corner of its
    /// monitor, so a change of the icon size keeps the arrangement instead of making icons overlap. Icons that no longer
    /// fit on their monitor lose their position, so the caller can give them a free cell. Returns those icons.
    /// </summary>
    public static IReadOnlyList<string> RescaleIconGrid(DesktopLayout layout, double oldCellWidth, double oldCellHeight, double newCellWidth, double newCellHeight, double margin)
    {
        var dropped = new List<string>();
        if (oldCellWidth <= 0 || oldCellHeight <= 0) return dropped;
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            foreach (var (id, placement) in arrangement.Icons.ToList())
            {
                MonitorInfo? monitor = arrangement.Monitors.FirstOrDefault(m => m.Key == placement.Monitor);
                RectD work = monitor?.WorkAreaDip ?? new RectD(0, 0, double.MaxValue, double.MaxValue);
                double originX = work.X + margin, originY = work.Y + margin;
                placement.X = originX + (placement.X - originX) * newCellWidth / oldCellWidth;
                placement.Y = originY + (placement.Y - originY) * newCellHeight / oldCellHeight;
                if (placement.X + newCellWidth > work.Right || placement.Y + newCellHeight > work.Bottom)
                {
                    arrangement.Icons.Remove(id);
                    dropped.Add(id);
                }
            }
        }
        return dropped;
    }

    public static Fence AddFence(DesktopLayout layout, string title, Arrangement arrangement, FencePlacement placement)
    {
        var fence = new Fence { Tabs = [new FenceTab { Title = title }] };
        layout.Fences.Add(fence);
        arrangement.Fences[fence.Id] = placement;
        return fence;
    }

    /// <summary>
    /// Creates a fence where the user drew a selection rectangle and moves the selected loose icons into it, in the
    /// given order. Icons that already sit in another fence stay there.
    /// </summary>
    public static Fence CreateFenceAround(DesktopLayout layout, string title, Arrangement arrangement, FencePlacement placement, IReadOnlyList<string> selectedIds)
    {
        var loose = selectedIds.Where(id => FindItem(layout, id) is null).ToList();
        Fence fence = AddFence(layout, title, arrangement, placement);
        if (loose.Count > 0) MoveItemsToTab(layout, loose, fence.Id, fence.Tabs[0].Id, 0);
        return fence;
    }

    /// <summary>Deletes a fence. Its items become loose again and rules that pointed at it stop matching anything.</summary>
    public static IReadOnlyList<string> RemoveFence(DesktopLayout layout, Guid fenceId)
    {
        Fence? fence = FindFence(layout, fenceId);
        if (fence is null) return [];
        layout.Fences.Remove(fence);
        foreach (Arrangement arrangement in layout.Arrangements.Values) arrangement.Fences.Remove(fenceId);
        foreach (SortRule rule in layout.Rules.Where(rule => rule.TargetFence == fenceId))
        {
            rule.TargetFence = Guid.Empty;
            rule.TargetTab = Guid.Empty;
        }
        return fence.Tabs.Where(tab => tab.Kind == TabKind.Items).SelectMany(tab => tab.Items).ToList();
    }

    /// <summary>Removes one tab. The last tab of a fence removes the whole fence. Returns the items that became loose.</summary>
    public static IReadOnlyList<string> RemoveTab(DesktopLayout layout, Guid fenceId, Guid tabId)
    {
        Fence? fence = FindFence(layout, fenceId);
        FenceTab? tab = fence?.Tabs.FirstOrDefault(candidate => candidate.Id == tabId);
        if (fence is null || tab is null) return [];
        if (fence.Tabs.Count == 1) return RemoveFence(layout, fenceId);
        int index = fence.Tabs.IndexOf(tab);
        fence.Tabs.RemoveAt(index);
        if (fence.ActiveTab >= index) fence.ActiveTab = Math.Max(0, fence.ActiveTab - 1);
        foreach (SortRule rule in layout.Rules.Where(rule => rule.TargetTab == tabId)) rule.TargetTab = Guid.Empty;
        return tab.Kind == TabKind.Items ? tab.Items.ToList() : [];
    }

    /// <summary>Stacks all tabs of one fence into another as extra tabs. Rules follow their tabs.</summary>
    public static void MergeFences(DesktopLayout layout, Guid sourceId, Guid targetId)
    {
        if (sourceId == targetId) throw new ArgumentException("A fence cannot be merged into itself.");
        Fence source = FindFence(layout, sourceId) ?? throw new ArgumentException("The source fence does not exist.", nameof(sourceId));
        Fence target = FindFence(layout, targetId) ?? throw new ArgumentException("The target fence does not exist.", nameof(targetId));
        target.Tabs.AddRange(source.Tabs);
        target.ActiveTab = target.Tabs.Count - source.Tabs.Count + source.ActiveTab;
        layout.Fences.Remove(source);
        foreach (Arrangement arrangement in layout.Arrangements.Values) arrangement.Fences.Remove(sourceId);
        foreach (SortRule rule in layout.Rules.Where(rule => rule.TargetFence == sourceId)) rule.TargetFence = targetId;
    }

    /// <summary>Moves one tab out into a fence of its own, placed in every arrangement next to the original.</summary>
    public static Fence DetachTab(DesktopLayout layout, Guid fenceId, Guid tabId)
    {
        Fence fence = FindFence(layout, fenceId) ?? throw new ArgumentException("The fence does not exist.", nameof(fenceId));
        FenceTab tab = fence.Tabs.FirstOrDefault(candidate => candidate.Id == tabId) ?? throw new ArgumentException("The tab does not exist.", nameof(tabId));
        if (fence.Tabs.Count < 2) throw new ArgumentException("A fence with one tab cannot give it away.");
        int index = fence.Tabs.IndexOf(tab);
        fence.Tabs.RemoveAt(index);
        if (fence.ActiveTab >= fence.Tabs.Count || fence.ActiveTab > index) fence.ActiveTab = Math.Max(0, fence.ActiveTab - 1);
        var detached = new Fence
        {
            Tabs = [tab],
            Color = fence.Color,
            Opacity = fence.Opacity,
            IconSize = fence.IconSize,
            ExpandOnHover = fence.ExpandOnHover,
        };
        layout.Fences.Add(detached);
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            if (!arrangement.Fences.TryGetValue(fenceId, out FencePlacement? placement)) continue;
            FencePlacement copy = placement.Clone();
            copy.X += 24;
            copy.Y += 24;
            copy.RolledUp = false;
            arrangement.Fences[detached.Id] = copy;
        }
        foreach (SortRule rule in layout.Rules.Where(rule => rule.TargetTab == tabId)) rule.TargetFence = detached.Id;
        return detached;
    }

    /// <summary>
    /// Records the items present now and returns those that were never seen before. When rules are on, each new item
    /// that is not in a fence yet and matches a rule goes into that rule's tab.
    /// </summary>
    public static IReadOnlyList<DesktopItem> RegisterItems(DesktopLayout layout, IReadOnlyCollection<DesktopItem> items, DateTime now)
    {
        var fresh = new List<DesktopItem>();
        foreach (DesktopItem item in items)
        {
            if (!layout.KnownItems.ContainsKey(item.Id)) fresh.Add(item);
            layout.KnownItems[item.Id] = now;
        }
        if (layout.Settings.ApplyRulesToNewItems || layout.Settings.AutoCategorizeAppsAndGames)
        {
            foreach (DesktopItem item in fresh)
            {
                if (FindItem(layout, item.Id) is not null) continue;
                if (layout.Arrangements.Values.Any(arrangement => arrangement.Icons.ContainsKey(item.Id))) continue;
                if (SortRules.FindTarget(layout, item, now, categoriesOnly: !layout.Settings.ApplyRulesToNewItems) is { } target) target.Tab.Items.Add(item.Id);
            }
        }
        return fresh;
    }

    /// <summary>Applies the rules to loose icons only; items the user put into a fence stay where they are. Returns the moved items.</summary>
    public static IReadOnlyList<string> SortLooseItems(DesktopLayout layout, IEnumerable<DesktopItem> items, DateTime now)
    {
        var moved = new List<string>();
        foreach (DesktopItem item in items)
        {
            if (FindItem(layout, item.Id) is not null) continue;
            if (SortRules.FindTarget(layout, item, now) is not { } target) continue;
            target.Tab.Items.Add(item.Id);
            foreach (Arrangement arrangement in layout.Arrangements.Values) arrangement.Icons.Remove(item.Id);
            moved.Add(item.Id);
        }
        return moved;
    }

    /// <summary>
    /// Forgets items that have not been on the desktop for <see cref="ForgetAfter"/>. Items gone for a shorter time keep
    /// their place, so a file that a sync client removes and brings back returns to its fence.
    /// </summary>
    public static int ForgetMissingItems(DesktopLayout layout, ISet<string> presentIds, DateTime now)
    {
        var forget = layout.KnownItems
            .Where(pair => !presentIds.Contains(pair.Key) && now - pair.Value > ForgetAfter)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (forget.Count == 0) return 0;
        foreach (string id in forget) layout.KnownItems.Remove(id);
        foreach (Fence fence in layout.Fences)
        {
            foreach (FenceTab tab in fence.Tabs) tab.Items.RemoveAll(forget.Contains);
        }
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            foreach (string id in forget) arrangement.Icons.Remove(id);
        }
        return forget.Count;
    }

    /// <summary>
    /// Sorts every items tab that keeps a sort order again, so new, renamed and changed items take their place, also after
    /// a restart. Returns whether an order changed.
    /// </summary>
    public static bool KeepSortOrders(DesktopLayout layout, IReadOnlyDictionary<string, DesktopItem> items, StringComparer nameComparer)
    {
        bool changed = false;
        foreach (FenceTab tab in layout.Fences.SelectMany(fence => fence.Tabs).Where(tab => tab.Kind == TabKind.Items && tab.Order != ItemOrder.Manual))
        {
            List<string> before = tab.Items;
            SortTab(tab, items, tab.Order, nameComparer);
            changed |= !before.SequenceEqual(tab.Items, StringComparer.Ordinal);
        }
        return changed;
    }

    /// <summary>
    /// Sorts a tab's items by the given order and keeps that order, so later items are sorted in too. Folders come first,
    /// as in Explorer. Rearranging the tab's icons by hand makes its order manual again.
    /// </summary>
    public static void SortTab(FenceTab tab, IReadOnlyDictionary<string, DesktopItem> items, ItemOrder order, StringComparer nameComparer)
    {
        tab.Order = order;
        if (order == ItemOrder.Manual) return;
        DesktopItem? Find(string id) => items.TryGetValue(id, out DesktopItem? item) ? item : null;
        IOrderedEnumerable<string> sorted = tab.Items.OrderBy(id => Find(id)?.Kind == ItemKind.Folder ? 0 : 1);
        sorted = order switch
        {
            ItemOrder.Type => sorted.ThenBy(id => Find(id)?.Extension ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(id => Find(id)?.Name ?? id, nameComparer),
            ItemOrder.Modified => sorted.ThenByDescending(id => Find(id)?.Modified ?? DateTime.MinValue),
            _ => sorted.ThenBy(id => Find(id)?.Name ?? id, nameComparer),
        };
        tab.Items = sorted.ToList();
    }

    public static LayoutSnapshot SaveSnapshot(DesktopLayout layout, string name, Arrangement current, DateTime now)
    {
        var snapshot = new LayoutSnapshot
        {
            Name = name,
            Created = now,
            Fences = LayoutJson.Clone(layout.Fences),
            Arrangement = LayoutJson.Clone(current),
        };
        layout.Snapshots.Add(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Replaces the fences with the snapshot's and its placement for the given monitor setup. Items the snapshot does
    /// not hold become loose; rules whose fence is not in the snapshot stop matching.
    /// </summary>
    public static void RestoreSnapshot(DesktopLayout layout, LayoutSnapshot snapshot, string setupKey, Arrangement adaptedArrangement)
    {
        layout.Fences = LayoutJson.Clone(snapshot.Fences);
        layout.Arrangements[setupKey] = adaptedArrangement;
        var fenceIds = layout.Fences.Select(fence => fence.Id).ToHashSet();
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            foreach (Guid stale in arrangement.Fences.Keys.Where(id => !fenceIds.Contains(id)).ToList()) arrangement.Fences.Remove(stale);
        }
        var tabIds = layout.Fences.SelectMany(fence => fence.Tabs).Select(tab => tab.Id).ToHashSet();
        foreach (SortRule rule in layout.Rules)
        {
            if (!fenceIds.Contains(rule.TargetFence)) rule.TargetFence = Guid.Empty;
            if (!tabIds.Contains(rule.TargetTab)) rule.TargetTab = Guid.Empty;
        }
        // An item that is now in a fence must not also stay a loose icon.
        var inFences = layout.Fences.SelectMany(fence => fence.Tabs).SelectMany(tab => tab.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Arrangement arrangement in layout.Arrangements.Values)
        {
            foreach (string id in arrangement.Icons.Keys.Where(inFences.Contains).ToList()) arrangement.Icons.Remove(id);
        }
    }
}
