using System.Globalization;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;

namespace NaxFolders.Services;

/// <summary>User interface text in English or German, chosen by the Windows display language.</summary>
internal static class Loc
{
    public static readonly bool German = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    private static string T(string english, string german) => German ? german : english;

    public static string AppName => "Nax-Folders";

    // Desktop and tray menu.
    public static string NewFence => T("New fence here", "Neuer Bereich hier");
    public static string NewPortal => T("New folder portal here...", "Neues Ordnerportal hier …");
    public static string OrganizeDesktop => T("Organize desktop automatically", "Desktop automatisch ordnen");
    public static string SortLoose => T("Sort loose icons by rules", "Lose Symbole nach Regeln einsortieren");
    public static string Rules => T("Sorting rules...", "Sortierregeln …");
    public static string Layouts => T("Layouts", "Anordnungen");
    public static string SaveLayout => T("Save current layout...", "Aktuelle Anordnung speichern …");
    public static string Restore => T("Restore", "Wiederherstellen");
    public static string Delete => T("Delete", "Löschen");
    public static string NoLayouts => T("(none saved yet)", "(noch keine gespeichert)");
    public static string Undo => T("Undo layout change", "Änderung rückgängig machen");
    public static string Redo => T("Redo layout change", "Änderung wiederholen");
    public static string HideAll => T("Hide icons and fences", "Symbole und Bereiche ausblenden");
    public static string ShowAll => T("Show icons and fences", "Symbole und Bereiche einblenden");
    public static string PauseOledFade => T("Pause OLED fade", "OLED-Abdunkeln pausieren");
    public static string Settings => T("Settings...", "Einstellungen …");
    public static string Exit => T("Exit Nax-Folders", "Nax-Folders beenden");

    // After drawing a selection rectangle.
    public static string CreateFenceWithIcons(int count) => T($"Create fence here with {count} {(count == 1 ? "icon" : "icons")}", $"Bereich hier mit {count} {(count == 1 ? "Symbol" : "Symbolen")} erstellen");
    public static string CreateEmptyFenceHere => T("Create empty fence here", "Leeren Bereich hier erstellen");
    public static string CreateFenceHere => T("Create fence here", "Bereich hier erstellen");

    // Fence menu.
    public static string Rename => T("Rename", "Umbenennen");
    public static string AddTab => T("Add tab", "Registerkarte hinzufügen");
    public static string AddPortalTab => T("Add folder portal tab...", "Ordnerportal als Registerkarte …");
    public static string Color => T("Color", "Farbe");
    public static string Opacity => T("Opacity", "Deckkraft");
    public static string IconSize => T("Icon size", "Symbolgröße");
    public static string IconSizeDefault => T("Like the desktop", "Wie der Desktop");
    public static string Small => T("Small", "Klein");
    public static string Medium => T("Medium", "Mittel");
    public static string Large => T("Large", "Groß");
    public static string ExtraLarge => T("Extra large", "Sehr groß");
    public static string SortBy => T("Sort by", "Sortieren nach");
    public static string ManualOrder => T("Manual", "Manuell");
    public static string ByName => T("Name", "Name");
    public static string ByType => T("Type", "Typ");
    public static string ByModified => T("Date modified", "Änderungsdatum");
    public static string KeepSorted => T("Keep sorted", "Sortiert halten");
    public static string RollUp => T("Roll up", "Einrollen");
    public static string RollDown => T("Roll down", "Ausrollen");
    public static string ExpandOnHover => T("Roll down while the mouse is over it", "Beim Darüberfahren ausrollen");
    public static string KeepVisible => T("Stay visible when icons are hidden", "Sichtbar bleiben, wenn Symbole ausgeblendet sind");
    public static string AddAsTabTo => T("Add as tab to", "Als Registerkarte hinzufügen zu");
    public static string DetachTab => T("Detach tab", "Registerkarte lösen");
    public static string RemoveTab => T("Remove tab (keeps icons)", "Registerkarte entfernen (Symbole bleiben)");
    public static string RemoveFence => T("Remove fence (keeps icons)", "Bereich entfernen (Symbole bleiben)");
    public static string OpenFolder => T("Open folder", "Ordner öffnen");
    public static string ChooseFolder => T("Choose folder...", "Ordner wählen …");
    public static string Back => T("Back", "Zurück");
    public static string MoveToMonitor => T("Move to monitor", "Auf Monitor verschieben");
    public static string MonitorName(int number, bool primary) => T($"Monitor {number}", $"Monitor {number}") + (primary ? T(" (main)", " (Haupt)") : "");

    // Item menu.
    public static string TakeOutOfFence => T("Take out of fence", "Aus dem Bereich nehmen");
    public static string MoveToFence => T("Move to fence", "In Bereich verschieben");

    // Text.
    public static string DefaultFenceTitle => T("New fence", "Neuer Bereich");
    public static string EmptyFence => T("Drag icons here", "Symbole hierher ziehen");
    public static string FolderUnavailable => T("This folder is not available.", "Dieser Ordner ist nicht verfügbar.");
    public static string LayoutNamePrompt => T("Name for this layout:", "Name für diese Anordnung:");
    public static string FenceNamePrompt => T("Fence name:", "Name des Bereichs:");
    public static string ChoosePortalFolder => T("Choose the folder this portal shows", "Ordner wählen, den das Portal zeigt");
    public static string Ok => "OK";
    public static string Cancel => T("Cancel", "Abbrechen");

    public static string StarterTitle(StarterCategory category) => category switch
    {
        StarterCategory.Programs => T("Programs", "Programme"),
        StarterCategory.Folders => T("Folders", "Ordner"),
        StarterCategory.Documents => T("Documents", "Dokumente"),
        StarterCategory.Pictures => T("Pictures", "Bilder"),
        StarterCategory.Media => T("Music and videos", "Musik und Videos"),
        _ => T("Archives and installers", "Archive und Installer"),
    };

    public static string ColorName((string Color, string English, string German) color) => German ? color.German : color.English;

    // Notifications.
    public static string WelcomeTitle => T("Nax-Folders is running", "Nax-Folders läuft");
    public static string WelcomeText => T("Draw a rectangle on the empty desktop to create a fence, or use the Nax-Folders icon in the notification area.", "Ziehen Sie auf dem freien Desktop einen Rahmen, um einen Bereich anzulegen, oder nutzen Sie das Nax-Folders-Symbol im Infobereich.");
    public static string ProblemTitle => T("Nax-Folders layout", "Nax-Folders-Anordnung");
    public static string LayoutUnreadable => T("The layout file could not be read, for example because another program holds it. Nax-Folders leaves the desktop as it is, accepts no changes and keeps trying to read the file.", "Die Anordnungsdatei konnte nicht gelesen werden, etwa weil ein anderes Programm sie geöffnet hat. Nax-Folders lässt den Desktop unverändert, nimmt keine Änderungen an und versucht weiter, die Datei zu lesen.");
    public static string LayoutRestored(string copy) => T($"The layout file was damaged. The last good copy was loaded, and the damaged file was kept as {copy}.", $"Die Anordnungsdatei war beschädigt. Die letzte gute Kopie wurde geladen, und die beschädigte Datei wurde als {copy} aufbewahrt.");
    public static string LayoutFromNewerVersion(string copy) => T($"The layout was saved by a newer version of Nax-Folders. It was kept as {copy}, because this version leaves out what it does not know when it saves.", $"Die Anordnung wurde von einer neueren Version von Nax-Folders gespeichert. Sie wurde als {copy} aufbewahrt, weil diese Version beim Speichern auslässt, was sie nicht kennt.");
    public static string LayoutDamaged(string copy) => T($"The layout file was damaged and no backup could be used. The damaged file was kept as {copy}, and an empty layout was started.", $"Die Anordnungsdatei war beschädigt, und keine Sicherung war nutzbar. Die beschädigte Datei wurde als {copy} aufbewahrt, und eine leere Anordnung wurde begonnen.");
    public static string AttachFailed => T("Nax-Folders could not connect to Explorer's desktop, so the fences are not shown. Restarting Nax-Folders may help; details are in the log.", "Nax-Folders konnte sich nicht mit dem Explorer-Desktop verbinden, daher werden keine Bereiche angezeigt. Ein Neustart von Nax-Folders kann helfen; Einzelheiten stehen im Protokoll.");
    public static string AutoArrangeOn => T("Explorer arranges the desktop icons automatically, so the fences cannot hold them. Right-click the desktop, open View and turn off \"Auto arrange icons\".", "Explorer ordnet die Desktopsymbole automatisch an, daher können die Bereiche sie nicht halten. Klicken Sie mit der rechten Maustaste auf den Desktop, öffnen Sie „Ansicht“ und schalten Sie „Symbole automatisch anordnen“ aus.");
    public static string RunningElevated => T("Nax-Folders was started as administrator. Windows then blocks the messages from Explorer that it needs, so it does not start. Start it normally, without \"Run as administrator\".", "Nax-Folders wurde als Administrator gestartet. Windows blockiert dann die Nachrichten von Explorer, die es braucht, daher startet es nicht. Starten Sie es normal, ohne „Als Administrator ausführen“.");
    public static string ModuleBlocked => T("Explorer restarted twice right after Nax-Folders connected to it, so Nax-Folders stays disconnected until it is started again. Your icons are all visible.", "Explorer wurde kurz nach dem Verbinden zweimal neu gestartet. Nax-Folders bleibt deshalb bis zum nächsten Start getrennt. Alle Symbole sind sichtbar.");
    public static string SaveFailed => T("Nax-Folders could not save the layout. It will try again with the next change.", "Nax-Folders konnte die Anordnung nicht speichern. Beim nächsten Ändern versucht es das erneut.");

    // Rules window.
    public static string RulesTitle => T("Sorting rules", "Sortierregeln");
    public static string RulesIntro => T("New desktop items go into the fence of the first rule they match. Every condition that is filled in must match.", "Neue Desktop-Elemente kommen in den Bereich der ersten passenden Regel. Jede ausgefüllte Bedingung muss zutreffen.");
    public static string RuleEnabled => T("Rule is on", "Regel ist aktiv");
    public static string RuleName => T("Name", "Name");
    public static string RuleExtensions => T("File types, for example jpg; png", "Dateitypen, zum Beispiel jpg; png");
    public static string RulePattern => T("Name patterns with * and ?, for example invoice*", "Namensmuster mit * und ?, zum Beispiel Rechnung*");
    public static string RuleKind => T("Kind", "Art");
    public static string RuleOlderThan => T("Only items unchanged for at least this many days (0 for any age)", "Nur Elemente, die so viele Tage unverändert sind (0 für jedes Alter)");
    public static string RuleTarget => T("Put into", "Ablegen in");
    public static string RuleNoTarget => T("(choose a fence)", "(Bereich wählen)");
    public static string NewRule => T("New rule", "Neue Regel");
    public static string MoveUp => T("Up", "Nach oben");
    public static string MoveDown => T("Down", "Nach unten");
    public static string ApplyRulesToNew => T("Sort new desktop items by these rules automatically", "Neue Desktop-Elemente automatisch nach diesen Regeln einsortieren");
    public static string UnnamedRule => T("Unnamed rule", "Unbenannte Regel");

    public static string KindName(ItemKindFilter kind) => kind switch
    {
        ItemKindFilter.Files => T("Files", "Dateien"),
        ItemKindFilter.Folders => T("Folders", "Ordner"),
        ItemKindFilter.Shortcuts => T("Shortcuts", "Verknüpfungen"),
        _ => T("Anything", "Alles"),
    };

    // Settings window.
    public static string SettingsTitle => T("Nax-Folders settings", "Nax-Folders-Einstellungen");
    public static string StartWithWindows => T("Start with Windows", "Mit Windows starten");
    public static string DoubleClickHides => T("Double-click the desktop to hide icons and fences", "Doppelklick auf den Desktop blendet Symbole und Bereiche aus");
    public static string SnapToGrid => T("Align loose icons to a grid", "Lose Symbole an einem Raster ausrichten");
    public static string DesktopIconSize => T("Icon size", "Symbolgröße");
    public static string OpenDataFolder => T("Open data folder", "Datenordner öffnen");
    public static string SeparateAppsAndGames => T("Separate apps and games", "Apps und Spiele trennen");
    public static string MatchCategoryLayouts => T("Match Apps and Games layout", "Layout von Apps und Spielen angleichen");
    public static string BeforeMatchingCategories => T("Before matching Apps and Games layout", "Vor dem Angleichen von Apps und Spielen");
    public static string AutoCategories => T("Recognize and sort new apps and games automatically", "Neue Apps und Spiele automatisch erkennen und einsortieren");
    public static string OledMode => T("OLED mode: dark colors, fade and hide while idle", "OLED-Modus: dunkle Farben, bei Inaktivität abdunkeln und ausblenden");
    public static string OledFadeAfter => T("Fade after (seconds)", "Abdunkeln nach (Sekunden)");
    public static string OledHideAfter => T("Hide after (seconds)", "Ausblenden nach (Sekunden)");
    public static string OledExplanation => T("Fences and desktop icons return when you move the mouse or press a key. Wallpaper and taskbar are controlled by Windows.", "Bereiche und Desktop-Symbole kehren bei Mausbewegung oder Tastendruck zurück. Hintergrundbild und Taskleiste werden von Windows gesteuert.");
    public static string BeforeCategorizing => T("Before separating apps and games", "Vor dem Trennen von Apps und Spielen");
    public static string CategoryName(ItemCategory category) => category switch { ItemCategory.Apps => T("Apps", "Apps"), ItemCategory.Games => T("Games", "Spiele"), _ => T("Any category", "Jede Kategorie") };
    public static string RuleCategory => T("Recognized category", "Erkannte Kategorie");
}
