using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class CategoryAndOledTests
{
    private static DesktopItem Link(string name, string target, string args = "") => new("C:\\Desk\\" + name + ".lnk", name, ItemKind.Shortcut, DateTime.Now) { LaunchTarget = target, LaunchArguments = args };
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        void Add(string name, string scenario, Action action) => tests.Add(("CategoryAndOledTests.cs", name, scenario, action));
        Add("launcher_game_uris_and_arguments", "Steam, Epic and Ubisoft game links and Steam/GOG launch arguments identify games.", () =>
        {
            foreach (var link in new[] { Link("A", "steam://rungameid/123"), Link("B", "com.epicgames.launcher://apps/a?foo=1&action=launch"), Link("C", "uplay://launch/123/0"), Link("D", "C:\\Steam\\steam.exe", "-silent -applaunch 123"), Link("E", "C:\\GOG\\GalaxyClient.exe", "/command=runGame /gameId=123"), Link("F", "battlenet://game/aris") })
                Check.That(AppCategories.Recognize(link) == ItemCategory.Games, "game launch metadata");
        });
        Add("launcher_clients_and_productivity_apps_stay_apps", "A game launcher itself and a program with Game in its title remain apps.", () =>
        {
            Check.That(AppCategories.Recognize(Link("Steam", "C:\\Steam\\steam.exe")) == ItemCategory.Apps, "the client is an app");
            Check.That(AppCategories.Recognize(Link("Game Guide", "C:\\Apps\\Editor.exe")) == ItemCategory.Apps, "title keywords do not decide");
        });
        Add("ambiguous_shortcuts_and_websites_are_left_alone", "Web bookmarks, document shortcuts, folders and unresolved targets are not guessed as applications.", () =>
        {
            foreach (var item in new[] { Link("Game", "https://example.org/game"), Link("Notes", "C:\\Docs\\notes.txt"), Link("Unknown", ""), Check.Folder("Games") })
                Check.That(AppCategories.Recognize(item) == ItemCategory.None, "ambiguous content stays put");
        });
        Add("direct_game_install_paths", "Direct executable shortcuts in Steam and GOG game libraries identify games.", () =>
        {
            Check.That(AppCategories.Recognize(Link("A", "E:\\SteamLibrary\\steamapps\\common\\Title\\Game.exe")) == ItemCategory.Games, "Steam library");
            Check.That(AppCategories.Recognize(Link("B", "D:\\GOG Games\\Title\\Game.exe")) == ItemCategory.Games, "GOG library");
        });
        Add("packaged_app_shell_targets_are_applications", "Packaged-app links can identify their target through the AppsFolder shell namespace.", () =>
        {
            Check.That(AppCategories.Recognize(Link("A", "::{4234d49b-0245-4df3-b780-3893943456e1}\\Vendor.App_123!App")) == ItemCategory.Apps, "packaged shell app");
        });
        Add("separation_reuses_categories_and_preserves_unknown_members", "Repeated separation creates two targets and no duplicate rules, while keeping unrelated members.", () =>
        {
            var existing = new Fence { Tabs = [new FenceTab { Items = ["unknown", "C:\\Desk\\Editor.lnk", "C:\\Desk\\Game.lnk"] }] };
            var layout = new DesktopLayout { Fences = [existing] };
            DesktopItem[] items = [Link("Editor", "C:\\Apps\\Editor.exe"), Link("Game", "steam://rungameid/123")];
            AppCategories.Organize(layout, items, c => c.ToString(), true);
            AppCategories.Organize(layout, items, c => c.ToString(), true);
            Check.That(layout.Fences.Count == 3 && layout.Rules.Count == 2, "no duplicated categories or rules");
            Check.Equal("unknown", existing.CurrentTab.Items, "unrecognized membership survives");
            Check.That(LayoutEditor.FindItem(layout, items[0].Id)?.Fence.AutoCategory == ItemCategory.Apps, "app target");
            Check.That(LayoutEditor.FindItem(layout, items[1].Id)?.Fence.AutoCategory == ItemCategory.Games, "game target");
        });
        Add("automatic_categories_only_sort_new_items", "Automatic discovery preserves a manually assigned item and routes new game shortcuts through the category rule.", () =>
        {
            var manual = new Fence { Tabs = [new FenceTab { Items = ["C:\\Desk\\Keep.lnk"] }] };
            var layout = new DesktopLayout { Fences = [manual] };
            DesktopItem[] items = [Link("Keep", "steam://rungameid/123"), Link("New", "steam://rungameid/456")];
            AppCategories.Organize(layout, items, c => c.ToString(), false);
            LayoutEditor.RegisterItems(layout, items, DateTime.Now);
            Check.That(LayoutEditor.FindItem(layout, items[0].Id)?.Fence == manual, "manual assignment stays");
            Check.That(LayoutEditor.FindItem(layout, items[1].Id)?.Fence.AutoCategory == ItemCategory.Games, "new game sorted");
        });
        Add("category_toggle_disables_background_category_rules", "Turning automatic categories off stops its generated rules while explicit user rules remain independent.", () =>
        {
            var layout = new DesktopLayout(); DesktopItem game = Link("A", "steam://rungameid/123");
            AppCategories.Organize(layout, [game], c => c.ToString(), false);
            layout.Settings.AutoCategorizeAppsAndGames = false;
            LayoutEditor.RegisterItems(layout, [game], DateTime.Now);
            Check.That(LayoutEditor.FindItem(layout, game.Id) is null, "disabled category did not move the new item");
        });
        Add("old_programs_fence_rule_is_upgraded", "The previous Programs shortcut rule no longer steals new games from the Games target.", () =>
        {
            var programs = new Fence { Tabs = [new FenceTab { Title = "Programme" }] };
            var layout = new DesktopLayout { Fences = [programs] };
            layout.Rules.Add(new SortRule { Name = "Programme", Kind = ItemKindFilter.Shortcuts, TargetFence = programs.Id, TargetTab = programs.CurrentTab.Id });
            var game = Link("Game", "steam://rungameid/123"); var app = Link("Editor", "C:\\Apps\\Editor.exe");
            AppCategories.Organize(layout, [app, game], c => c.ToString(), true);
            Check.That(layout.Fences.Count == 2 && programs.AutoCategory == ItemCategory.Apps, "existing Programs target is reused");
            var fresh = Link("New game", "battlenet://game/abc");
            LayoutEditor.RegisterItems(layout, [fresh], DateTime.Now);
            Check.That(LayoutEditor.FindItem(layout, fresh.Id)?.Fence.AutoCategory == ItemCategory.Games, "legacy rule does not intercept game");
        });
        Add("category_rules_and_oled_setting_round_trip", "Category markers, rule filters and OLED preference survive saving and loading.", () =>
        {
            var layout = new DesktopLayout(); AppCategories.Organize(layout, [Link("A", "steam://rungameid/123")], c => c.ToString(), true);
            layout.Settings.OledMode = false;
            DesktopLayout loaded = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            Check.That(loaded.Fences.Single().AutoCategory == ItemCategory.Games && loaded.Rules.Single().Category == ItemCategory.Games && !loaded.Settings.OledMode, "round trip");
        });
        Add("oled_idle_boundaries_and_wake", "Content stays bright through a minute, fades monotonically, hides at ninety seconds and restores on activity.", () =>
        {
            Check.That(OledProtection.Opacity(true, TimeSpan.FromSeconds(60)) == 255, "bright through 60 seconds");
            int previous = 255;
            for (int second = 61; second <= 90; second++) { int next = OledProtection.Opacity(true, TimeSpan.FromSeconds(second)); Check.That(next < previous, "fade must progress"); previous = next; }
            Check.That(previous == 0 && OledProtection.Opacity(true, TimeSpan.FromDays(100)) == 0, "fully hidden");
            Check.That(OledProtection.Opacity(true, TimeSpan.Zero) == 255 && OledProtection.Opacity(false, TimeSpan.FromDays(100)) == 255, "wake and disable restore brightness");
        });
    }
}
