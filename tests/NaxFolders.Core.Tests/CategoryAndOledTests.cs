using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;

internal static class CategoryAndOledTests
{
    private static DesktopItem Link(string name, string target, string args = "") => new("C:\\Desk\\" + name + ".lnk", name, ItemKind.Shortcut, DateTime.Now) { LaunchTarget = target, LaunchArguments = args };
    public static void AddTo(List<(string File, string Name, string Scenario, Action Body)> tests)
    {
        void Add(string name, string scenario, Action action) => tests.Add(("CategoryAndOledTests.cs", name, scenario, action));
        Add("category_layout_uses_one_grid_for_unequal_counts", "The former 37-app/39-game split and current 40/39 split both use eight columns and five rows, independent of category order.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6, AnchorInset: 22);
            foreach (int apps in new[] { 37, 40 })
            {
                var size = CategoryFenceLayout.Create([apps, 39], grid, 1720, 1392);
                Check.That(size == new CategoryFenceLayout(8, 5, 620, 463), "category counts produced different visual layouts");
                Check.That(CategoryFenceLayout.Create([39, apps], grid, 1720, 1392) == size, "category order changed the layout");
                foreach (int count in new[] { apps, 39 })
                {
                    var view = FenceViewport.Create(grid, new(0, 0, size.Width, size.Height), count, 0);
                    Check.That(view.Columns == 8 && view.Rows == 5 && !view.CanScroll, "the shared frame changed its icon grid or hid content");
                }
            }
        });
        Add("matching_category_frames_keeps_monitor_anchors", "Matching existing frames preserves their top-left and top-right monitor anchors without changing the requested grid.", () =>
        {
            var size = new CategoryFenceLayout(8, 5, 620, 463);
            var area = new PixelRect(-1920, -200, 1520, 1192);
            PixelRect[] original = [new(-1920, -200, -1376, 348), new(900, -200, 1520, 263)];
            var matched = size.Place(original, [area, area]);
            Check.That(matched[0] == new PixelRect(-1920, -200, -1300, 263) && matched[1] == original[1], "matching moved anchored categories");
            Check.That(size.Place(matched, [area, area]).SequenceEqual(matched), "matching twice moved a frame");
        });
        Add("matching_adjacent_categories_retains_the_gap", "Growing the narrower category keeps adjacent frames separate with their original gap, and preserves intentional overlaps.", () =>
        {
            var size = new CategoryFenceLayout(8, 5, 620, 463);
            var area = new PixelRect(0, 0, 3440, 1392);
            var matched = size.Place([new(0, 0, 544, 548), new(552, 0, 1172, 463)], [area, area]);
            Check.That(matched[0].Right + 8 == matched[1].Left, "matching overlapped adjacent categories or lost their gap");
            var overlap = size.Place([new(0, 0, 544, 548), new(200, 0, 820, 463)], [area, area]);
            Check.That(overlap[1].Left == 200, "an intentional overlap was rearranged");
        });
        Add("shared_category_grid_bounds_large_collections", "Large category collections share a bounded viewport and keep reachable overflow rows.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6);
            var size = CategoryFenceLayout.Create([500, 39], grid, 1720, 1392);
            Check.That(size.Width <= 1720 && size.Height <= 1392, "the shared category frame left its work area");
            var view = FenceViewport.Create(grid, new(0, 0, size.Width, size.Height), 500, 4095);
            Check.That(view.Columns == size.Columns && view.Rows == size.Rows && view.FirstRow == view.MaxFirstRow && view.IsVisible(499), "the common grid lost the last overflow item");
        });
        Add("new_item_in_a_matched_pair_keeps_the_users_columns", "A new item that overflows a matched pair the user made ten columns wide adds a row and keeps the ten columns, while a pair that already scrolled, or an icon dragged in, keeps its size.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6);
            var wide = new PixelRect(0, 0, 10 * 76 + 12, 85 + 38);
            Check.That(CategoryFenceLayout.ColumnsOf(wide, grid) == 10, "the columns of a frame were misread");
            Check.That(CategoryFenceLayout.ShouldGrow(grid, wide, 10, 11), "a new item that overflowed the pair did not grow it");
            var grown = CategoryFenceLayout.Grow(CategoryFenceLayout.ColumnsOf(wide, grid), CategoryFenceLayout.RowsOf(wide, grid), [11], [11, 4], grid, 1392);
            Check.That(grown == new CategoryFenceLayout(10, 2, 772, 208), "growing the pair changed its columns");
            // Apps already scrolls with 60 items at the 10 x 2 size the user chose; a 21st game adds the one row Games
            // needs, instead of pulling both frames to the full height Apps would need.
            var oneRow = CategoryFenceLayout.Grow(10, 2, [21], [60, 21], grid, 1392);
            Check.That(oneRow == new CategoryFenceLayout(10, 3, 784, 293), "a frame that already scrolled decided the growth of the pair");
            Check.That(!CategoryFenceLayout.ShouldGrow(grid, wide, 12, 13), "a pair the user keeps small and scrolling was grown");
            Check.That(!CategoryFenceLayout.ShouldGrow(grid, wide, 11, 11), "an icon dragged into a full fence grew the pair");
            var withGutter = new PixelRect(0, 0, 10 * 76 + 12 + FenceViewport.ScrollbarWidth, 85 + 38);
            Check.That(CategoryFenceLayout.ColumnsOf(withGutter, grid) == 10, "a scrollbar gutter was counted as a column");
        });
        Add("diagonal_categories_move_once_when_they_grow", "When the grown frames of two diagonally placed categories overlap, the lower one moves to the right once and the first move is not overwritten.", () =>
        {
            var size = new CategoryFenceLayout(8, 5, 620, 463);
            var area = new PixelRect(0, 0, 3440, 1392);
            var matched = size.Place([new(0, 0, 300, 300), new(310, 310, 610, 610)], [area, area]);
            Check.That(matched[0] == new PixelRect(0, 0, 620, 463), "the upper frame moved");
            Check.That(matched[1] == new PixelRect(630, 310, 1250, 773), "the lower frame was moved twice or the first move was lost");
        });
        Add("new_category_items_grow_the_common_grid", "The next application after a full 40-item layout adds a shared row while keeping eight columns and the same cell spacing.", () =>
        {
            var grid = new FenceGrid(32, 76, 85, 6);
            var size = CategoryFenceLayout.Create([41, 39], grid, 1720, 1392);
            Check.That(size == new CategoryFenceLayout(8, 6, 620, 548), "adding an item changed only one category's capacity");
        });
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
        Add("oled_custom_delays_are_clamped_and_persist", "Custom OLED fade and hide delays clamp inverted or extreme values, drive opacity curves and survive JSON serialization.", () =>
        {
            var (fade, hide) = OledProtection.NormalizeDelays(1, 0);
            Check.That(fade == OledProtection.MinFadeSeconds && hide == fade + 5, "out-of-range delays are clamped with a five-second fade window");
            Check.That(OledProtection.Opacity(true, TimeSpan.FromSeconds(120), 120, 180) == 255, "custom fade start stays bright");
            Check.That(OledProtection.Opacity(true, TimeSpan.FromSeconds(150), 120, 180) is > 120 and < 135, "custom midpoint is half-faded");
            Check.That(OledProtection.Opacity(true, TimeSpan.FromSeconds(180), 120, 180) == 0, "custom hide time reaches zero");
            var layout = new DesktopLayout();
            layout.Settings.OledFadeSeconds = 120;
            layout.Settings.OledHideSeconds = 180;
            DesktopLayout loaded = LayoutJson.Deserialize(LayoutJson.Serialize(layout));
            Check.That(loaded.Settings.OledFadeSeconds == 120 && loaded.Settings.OledHideSeconds == 180, "custom OLED delays round-trip");
        });
    }
}
