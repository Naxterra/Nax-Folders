using NaxFolders.Core.Model;

namespace NaxFolders.Core.Layout;

/// <summary>The fence categories "Organize my desktop" can create, each with the rule that fills it.</summary>
public enum StarterCategory
{
    Programs,
    Folders,
    Documents,
    Pictures,
    Media,
    Archives,
}

public static class StarterFences
{
    private static readonly (StarterCategory Category, string Color, ItemKindFilter Kind, string Extensions)[] Categories =
    [
        (StarterCategory.Programs, "#0F2A44", ItemKindFilter.Shortcuts, ""),
        (StarterCategory.Folders, "#4A3415", ItemKindFilter.Folders, ""),
        (StarterCategory.Documents, "#13423A", ItemKindFilter.Files, "pdf; doc; docx; odt; rtf; txt; md; xls; xlsx; ods; csv; ppt; pptx; odp"),
        (StarterCategory.Pictures, "#3B1F4A", ItemKindFilter.Files, "jpg; jpeg; png; gif; bmp; webp; heic; tif; tiff; svg; ico; raw"),
        (StarterCategory.Media, "#4A1F2C", ItemKindFilter.Files, "mp3; flac; wav; ogg; m4a; mp4; mkv; avi; mov; webm; wmv"),
        (StarterCategory.Archives, "#1E1E2A", ItemKindFilter.Files, "zip; 7z; rar; tar; gz; iso; exe; msi"),
    ];

    /// <summary>
    /// Creates a fence and a rule for every category that at least one loose item belongs to, then sorts the loose items
    /// into them. Categories with an existing rule of the same name are skipped. Returns the new fences; the caller places them.
    /// </summary>
    public static IReadOnlyList<Fence> Create(DesktopLayout layout, IReadOnlyCollection<DesktopItem> looseItems, Func<StarterCategory, string> title, DateTime now)
    {
        var created = new List<Fence>();
        foreach (var (category, color, kind, extensions) in Categories)
        {
            string name = title(category);
            if (layout.Rules.Any(rule => string.Equals(rule.Name, name, StringComparison.CurrentCultureIgnoreCase))) continue;
            var rule = new SortRule { Name = name, Kind = kind, Extensions = extensions };
            if (!looseItems.Any(item => SortRules.Matches(rule, item, now))) continue;
            var fence = new Fence { Color = color, Tabs = [new FenceTab { Title = name }] };
            rule.TargetFence = fence.Id;
            rule.TargetTab = fence.Tabs[0].Id;
            layout.Fences.Add(fence);
            layout.Rules.Add(rule);
            created.Add(fence);
        }
        LayoutEditor.SortLooseItems(layout, looseItems, now);
        return created;
    }
}
