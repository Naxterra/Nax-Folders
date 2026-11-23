using System.Text.Json.Serialization;

namespace NaxFolders.Core.Model;

/// <summary>Everything the user arranged: fences, sorting rules, placements per monitor setup and saved snapshots.</summary>
public sealed class DesktopLayout
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<Fence> Fences { get; set; } = [];
    public List<SortRule> Rules { get; set; } = [];

    /// <summary>Placements per monitor setup, keyed by <see cref="MonitorSetup.KeyOf"/>.</summary>
    public Dictionary<string, Arrangement> Arrangements { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The setup key that was in use last, so a new setup can start from the arrangement seen most recently.</summary>
    public string LastSetup { get; set; } = "";

    public List<LayoutSnapshot> Snapshots { get; set; } = [];
    public LayoutSettings Settings { get; set; } = new();

    /// <summary>Every desktop item seen so far with the time it was last seen. New items are those missing here.</summary>
    public Dictionary<string, DateTime> KnownItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class LayoutSettings
{
    public int IconSize { get; set; } = 48;
    public bool QuickHideOnDoubleClick { get; set; } = true;
    public bool SnapToGrid { get; set; } = true;
    public bool ApplyRulesToNewItems { get; set; } = true;
    public bool AutoCategorizeAppsAndGames { get; set; } = true;
    public bool OledMode { get; set; } = true;
    public int OledFadeSeconds { get; set; } = 60;
    public int OledHideSeconds { get; set; } = 90;
}

public enum TabKind
{
    /// <summary>Holds desktop items chosen by the user or by a rule.</summary>
    Items,

    /// <summary>Shows the live contents of a folder.</summary>
    Portal,
}

public enum ItemOrder
{
    Manual,
    Name,
    Type,
    Modified,
}

public sealed class Fence
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public List<FenceTab> Tabs { get; set; } = [];
    public int ActiveTab { get; set; }

    /// <summary>Background color as #RRGGBB.</summary>
    public string Color { get; set; } = FencePalette.Default;

    /// <summary>Background opacity from 0.1 to 1.</summary>
    public double Opacity { get; set; } = 0.75;

    /// <summary>Icon size in device independent pixels, or 0 for the layout's default.</summary>
    public int IconSize { get; set; }

    public bool KeepVisibleOnQuickHide { get; set; }
    public bool ExpandOnHover { get; set; } = true;
    public ItemCategory AutoCategory { get; set; }

    [JsonIgnore]
    public FenceTab CurrentTab => Tabs[Math.Clamp(ActiveTab, 0, Tabs.Count - 1)];

    [JsonIgnore]
    public string Title => CurrentTab.Title;
}

public sealed class FenceTab
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public TabKind Kind { get; set; }

    /// <summary>Desktop item ids in display order (items tabs only).</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>The folder a portal tab shows.</summary>
    public string? FolderPath { get; set; }

    public ItemOrder Order { get; set; }
}

public enum ItemKindFilter
{
    Any,
    Files,
    Folders,
    Shortcuts,
}

/// <summary>Puts matching desktop items into a fence tab. Every condition that is set must match.</summary>
public sealed class SortRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";

    /// <summary>File extensions separated by semicolons, commas or spaces, for example "jpg; png".</summary>
    public string Extensions { get; set; } = "";

    /// <summary>Name patterns with * and ? separated by semicolons, for example "invoice*; *scan*".</summary>
    public string NamePattern { get; set; } = "";

    public ItemKindFilter Kind { get; set; }
    public ItemCategory Category { get; set; }

    /// <summary>Matches only items last changed at least this many days ago, or 0 to ignore the age.</summary>
    public int OlderThanDays { get; set; }

    /// <summary>The longest age a rule accepts, a hundred years.</summary>
    public const int MaxOlderThanDays = 36_500;

    public Guid TargetFence { get; set; }
    public Guid TargetTab { get; set; }
}

/// <summary>Where fences and loose icons sit for one monitor setup.</summary>
public sealed class Arrangement
{
    /// <summary>The monitors this arrangement was made for, used to adapt it to another setup.</summary>
    public List<MonitorInfo> Monitors { get; set; } = [];

    public Dictionary<Guid, FencePlacement> Fences { get; set; } = [];

    /// <summary>Loose desktop icons (not inside a fence) by item id.</summary>
    public Dictionary<string, IconPlacement> Icons { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A fence rectangle in device independent pixels, relative to its monitor's top left corner.</summary>
public sealed class FencePlacement
{
    public string Monitor { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 320;
    public double Height { get; set; } = 220;
    public bool RolledUp { get; set; }
    public int ScrollRow { get; set; }

    public FencePlacement Clone() => (FencePlacement)MemberwiseClone();
}

/// <summary>A loose icon's top left corner in device independent pixels, relative to its monitor.</summary>
public sealed class IconPlacement
{
    public string Monitor { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
}

/// <summary>A monitor in physical pixels with its scale factor, as Windows reports it.</summary>
public sealed class MonitorInfo
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int WorkLeft { get; set; }
    public int WorkTop { get; set; }
    public int WorkWidth { get; set; }
    public int WorkHeight { get; set; }
    public double Scale { get; set; } = 1;
    public bool Primary { get; set; }

    [JsonIgnore]
    public string Key => $"{Left},{Top},{Width}x{Height}";

    /// <summary>The work area (without the taskbar) in device independent pixels relative to the monitor.</summary>
    [JsonIgnore]
    public RectD WorkAreaDip => new((WorkLeft - Left) / Scale, (WorkTop - Top) / Scale, WorkWidth / Scale, WorkHeight / Scale);

    [JsonIgnore]
    public double WidthDip => Width / Scale;

    [JsonIgnore]
    public double HeightDip => Height / Scale;
}

/// <summary>A named copy of the fences and their placement, restorable later.</summary>
public sealed class LayoutSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTime Created { get; set; }
    public List<Fence> Fences { get; set; } = [];
    public Arrangement Arrangement { get; set; } = new();
}

public static class FencePalette
{
    public const string Default = "#1E1E2A";

    /// <summary>The colors offered in the fence menu, with an English and a German name.</summary>
    public static readonly (string Color, string English, string German)[] Colors =
    [
        ("#1E1E2A", "Graphite", "Graphit"),
        ("#0F2A44", "Midnight blue", "Nachtblau"),
        ("#13423A", "Pine", "Tanne"),
        ("#3B1F4A", "Plum", "Pflaume"),
        ("#4A1F2C", "Wine", "Wein"),
        ("#4A3415", "Amber", "Bernstein"),
        ("#F2F2F2", "Frost", "Frost"),
    ];
}

/// <summary>A rectangle of doubles, kept free of UI frameworks so the layout logic can be tested.</summary>
public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool IntersectsWith(RectD other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>A desktop or folder item as the rules see it.</summary>
public sealed record DesktopItem(string Id, string Name, ItemKind Kind, DateTime Modified)
{
    public string LaunchTarget { get; init; } = "";
    public string LaunchArguments { get; init; } = "";
    public string Extension => Kind is ItemKind.File or ItemKind.Shortcut ? Path.GetExtension(Id).TrimStart('.').ToLowerInvariant() : "";
}

public enum ItemCategory { None, Apps, Games }

public enum ItemKind
{
    File,
    Folder,
    Shortcut,

    /// <summary>A shell item without a file, such as the Recycle Bin or This PC.</summary>
    Virtual,
}
