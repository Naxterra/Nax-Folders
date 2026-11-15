using System.Text.Json;
using System.Text.Json.Serialization;
using NaxFolders.Core.Model;

namespace NaxFolders.Core.Storage;

public static class LayoutJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(DesktopLayout layout) => JsonSerializer.Serialize(layout, Options);

    /// <summary>Reads a layout and repairs what a hand edit or an older version can leave behind. Throws on invalid JSON.</summary>
    public static DesktopLayout Deserialize(string json)
    {
        DesktopLayout layout = JsonSerializer.Deserialize<DesktopLayout>(json, Options) ?? throw new JsonException("The layout file holds no layout.");
        Normalize(layout);
        return layout;
    }

    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;

    /// <summary>Fills missing collections, restores case-insensitive item keys, gives every fence a tab and keeps each item in one tab.</summary>
    public static void Normalize(DesktopLayout layout)
    {
        layout.Fences = (layout.Fences ?? []).Where(fence => fence is not null).ToList();
        layout.Rules = (layout.Rules ?? []).Where(rule => rule is not null).ToList();
        layout.Snapshots = (layout.Snapshots ?? []).Where(snapshot => snapshot is not null).ToList();
        layout.Settings ??= new LayoutSettings();
        layout.LastSetup ??= "";
        layout.Settings.IconSize = Math.Clamp(layout.Settings.IconSize, 16, 256);
        var knownItems = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, lastSeen) in layout.KnownItems ?? [])
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (!knownItems.TryGetValue(id, out DateTime previous) || lastSeen > previous) knownItems[id] = lastSeen;
        }
        layout.KnownItems = knownItems;
        foreach (SortRule rule in layout.Rules)
        {
            rule.Name ??= "";
            rule.Extensions ??= "";
            rule.NamePattern ??= "";
            rule.OlderThanDays = Math.Clamp(rule.OlderThanDays, 0, SortRule.MaxOlderThanDays);
        }

        var arrangements = new Dictionary<string, Arrangement>(StringComparer.Ordinal);
        foreach (var (key, arrangement) in layout.Arrangements ?? [])
        {
            if (arrangement is null) continue;
            NormalizeArrangement(arrangement);
            arrangements[key] = arrangement;
        }
        layout.Arrangements = arrangements;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NormalizeFences(layout.Fences, seen);
        foreach (LayoutSnapshot snapshot in layout.Snapshots)
        {
            snapshot.Name ??= "";
            snapshot.Fences = (snapshot.Fences ?? []).Where(fence => fence is not null).ToList();
            NormalizeFences(snapshot.Fences, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            snapshot.Arrangement ??= new Arrangement();
            NormalizeArrangement(snapshot.Arrangement);
        }
    }

    private static void NormalizeFences(List<Fence> fences, HashSet<string> seen)
    {
        // Fence and tab ids must be unique. A copy left by a hand edit gets new ids, so it does not share the other's
        // placement and rules, and every lookup finds the fence that was meant.
        var fenceIds = new HashSet<Guid>();
        var tabIds = new HashSet<Guid>();
        foreach (Fence fence in fences)
        {
            if (!fenceIds.Add(fence.Id)) { fence.Id = Guid.NewGuid(); fenceIds.Add(fence.Id); }
            foreach (FenceTab tab in fence.Tabs ?? [])
                if (tab is not null && !tabIds.Add(tab.Id)) { tab.Id = Guid.NewGuid(); tabIds.Add(tab.Id); }
        }
        foreach (Fence fence in fences)
        {
            fence.Tabs = (fence.Tabs ?? []).Where(tab => tab is not null).ToList();
            if (fence.Tabs.Count == 0) fence.Tabs.Add(new FenceTab());
            fence.ActiveTab = Math.Clamp(fence.ActiveTab, 0, fence.Tabs.Count - 1);
            fence.Color = IsColor(fence.Color) ? fence.Color : FencePalette.Default;
            fence.Opacity = double.IsFinite(fence.Opacity) ? Math.Clamp(fence.Opacity, 0.1, 1) : 0.75;
            fence.IconSize = fence.IconSize == 0 ? 0 : Math.Clamp(fence.IconSize, 16, 256);
            foreach (FenceTab tab in fence.Tabs)
            {
                tab.Title ??= "";
                // An item may sit in one tab only; the first occurrence wins.
                tab.Items = (tab.Items ?? []).Where(id => !string.IsNullOrEmpty(id) && seen.Add(id)).ToList();
                if (tab.Kind == TabKind.Portal && string.IsNullOrWhiteSpace(tab.FolderPath)) tab.Kind = TabKind.Items;
            }
        }
    }

    private static void NormalizeArrangement(Arrangement arrangement)
    {
        arrangement.Monitors = (arrangement.Monitors ?? []).Where(monitor => monitor is not null && monitor.Width > 0 && monitor.Height > 0).ToList();
        foreach (MonitorInfo monitor in arrangement.Monitors)
        {
            if (!double.IsFinite(monitor.Scale) || monitor.Scale <= 0) monitor.Scale = 1;
        }
        arrangement.Fences = new Dictionary<Guid, FencePlacement>(
            (arrangement.Fences ?? []).Where(pair => pair.Value is not null && IsFinite(pair.Value)));
        var icons = new Dictionary<string, IconPlacement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, placement) in arrangement.Icons ?? [])
        {
            if (!string.IsNullOrEmpty(id) && placement is not null && double.IsFinite(placement.X) && double.IsFinite(placement.Y))
                icons.TryAdd(id, placement);
        }
        arrangement.Icons = icons;
        foreach (FencePlacement placement in arrangement.Fences.Values)
        {
            placement.Monitor ??= "";
            placement.ScrollRow = Math.Clamp(placement.ScrollRow, 0, 4095);
        }
        foreach (IconPlacement placement in arrangement.Icons.Values) placement.Monitor ??= "";
    }

    private static bool IsFinite(FencePlacement placement) =>
        double.IsFinite(placement.X) && double.IsFinite(placement.Y) && double.IsFinite(placement.Width) && double.IsFinite(placement.Height);

    public static bool IsColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
}
