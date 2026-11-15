using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;
using NaxFolders.Services;

namespace NaxFolders.Views;

/// <summary>Builds the small dialogs in code, with the same spacing everywhere.</summary>
internal static class DialogParts
{
    public static Window Window(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterScreen,
        ShowInTaskbar = true,
        Topmost = true,
    };

    public static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 3) };

    public static StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (Button button in buttons)
        {
            button.MinWidth = 88;
            button.Margin = new Thickness(8, 0, 0, 0);
            button.Padding = new Thickness(10, 3, 10, 3);
            panel.Children.Add(button);
        }
        return panel;
    }
}

/// <summary>Asks for one line of text.</summary>
internal static class InputDialog
{
    public static string? Ask(string title, string prompt, string initial)
    {
        Window window = DialogParts.Window(title, 380);
        var box = new TextBox { Text = initial, Padding = new Thickness(3) };
        var ok = new Button { Content = Loc.Ok, IsDefault = true };
        var cancel = new Button { Content = Loc.Cancel, IsCancel = true };
        ok.Click += (_, _) => window.DialogResult = true;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(DialogParts.Label(prompt));
        panel.Children.Add(box);
        panel.Children.Add(DialogParts.Buttons(ok, cancel));
        window.Content = panel;
        window.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return window.ShowDialog() == true ? box.Text : null;
    }
}

/// <summary>Edits the sorting rules on a copy; OK hands the result back as one undoable change.</summary>
internal sealed class RulesWindow : Window
{
    private readonly List<SortRule> _rules;
    private readonly List<(Fence Fence, FenceTab Tab, string Label)> _targets;
    private readonly ListBox _list = new() { Height = 300 };
    private readonly CheckBox _enabled = new() { Content = Loc.RuleEnabled, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBox _name = new();
    private readonly TextBox _extensions = new();
    private readonly TextBox _pattern = new();
    private readonly ComboBox _kind = new();
    private readonly ComboBox _category = new();
    private readonly TextBox _days = new();
    private readonly ComboBox _target = new();
    private readonly StackPanel _editor = new();
    private bool _loading;

    public RulesWindow(DesktopLayout layout, Action<List<SortRule>, bool> apply, Action sortNow)
    {
        Title = Loc.RulesTitle;
        Width = 760;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _rules = LayoutJson.Clone(layout.Rules);
        _targets = layout.Fences
            .SelectMany(fence => fence.Tabs.Where(tab => tab.Kind == TabKind.Items).Select(tab => (fence, tab, fence.Tabs.Count > 1 ? $"{TabTitle(fence.Tabs[0])} › {TabTitle(tab)}" : TabTitle(tab))))
            .ToList();

        foreach (ItemKindFilter kind in Enum.GetValues<ItemKindFilter>()) _kind.Items.Add(Loc.KindName(kind));
        foreach (ItemCategory category in Enum.GetValues<ItemCategory>()) _category.Items.Add(Loc.CategoryName(category));
        _target.Items.Add(Loc.RuleNoTarget);
        foreach (var target in _targets) _target.Items.Add(target.Label);

        var applyToNew = new CheckBox { Content = Loc.ApplyRulesToNew, IsChecked = layout.Settings.ApplyRulesToNewItems, Margin = new Thickness(0, 12, 0, 0) };

        var left = new StackPanel { Width = 250, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(_list);
        var listButtons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        listButtons.Children.Add(SmallButton(Loc.NewRule, AddRule));
        listButtons.Children.Add(SmallButton(Loc.Delete, DeleteRule));
        listButtons.Children.Add(SmallButton(Loc.MoveUp, () => MoveRule(-1)));
        listButtons.Children.Add(SmallButton(Loc.MoveDown, () => MoveRule(1)));
        left.Children.Add(listButtons);

        _editor.Children.Add(_enabled);
        AddField(Loc.RuleName, _name);
        AddField(Loc.RuleExtensions, _extensions);
        AddField(Loc.RulePattern, _pattern);
        AddField(Loc.RuleKind, _kind);
        AddField(Loc.RuleCategory, _category);
        AddField(Loc.RuleOlderThan, _days);
        AddField(Loc.RuleTarget, _target);

        var columns = new DockPanel();
        DockPanel.SetDock(left, Dock.Left);
        columns.Children.Add(left);
        columns.Children.Add(_editor);

        var ok = new Button { Content = Loc.Ok, IsDefault = true };
        var cancel = new Button { Content = Loc.Cancel, IsCancel = true };
        // IsCancel closes only modal dialogs; this window is not modal.
        cancel.Click += (_, _) => Close();
        var sort = new Button { Content = Loc.SortLoose };
        // The layout always gets a copy: this window keeps editing its own list after "Sort loose icons", and those edits,
        // or Cancel, must not change the rules in use without an undo state and a save.
        ok.Click += (_, _) =>
        {
            apply(LayoutJson.Clone(_rules), applyToNew.IsChecked == true);
            Close();
        };
        sort.Click += (_, _) =>
        {
            apply(LayoutJson.Clone(_rules), applyToNew.IsChecked == true);
            sortNow();
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = Loc.RulesIntro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        root.Children.Add(columns);
        root.Children.Add(applyToNew);
        root.Children.Add(DialogParts.Buttons(sort, ok, cancel));
        Content = root;

        _list.SelectionChanged += (_, _) => LoadEditor();
        _enabled.Click += (_, _) => StoreEditor();
        foreach (TextBox box in new[] { _name, _extensions, _pattern, _days }) box.TextChanged += (_, _) => StoreEditor();
        _kind.SelectionChanged += (_, _) => StoreEditor();
        _category.SelectionChanged += (_, _) => StoreEditor();
        _target.SelectionChanged += (_, _) => StoreEditor();
        RefreshList(_rules.Count > 0 ? 0 : -1);
    }

    private static string TabTitle(FenceTab tab) =>
        tab.Title.Length > 0 ? tab.Title : tab.FolderPath is { } path ? System.IO.Path.GetFileName(path) : Loc.DefaultFenceTitle;

    private static Button SmallButton(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 2, 8, 2) };
        button.Click += (_, _) => action();
        return button;
    }

    private void AddField(string label, Control control)
    {
        _editor.Children.Add(DialogParts.Label(label));
        control.Padding = new Thickness(3);
        _editor.Children.Add(control);
    }

    private SortRule? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _rules.Count ? _rules[_list.SelectedIndex] : null;

    private void RefreshList(int select)
    {
        _loading = true;
        _list.Items.Clear();
        foreach (SortRule rule in _rules) _list.Items.Add(ListLabel(rule));
        _loading = false;
        _list.SelectedIndex = select;
        LoadEditor();
    }

    private static string ListLabel(SortRule rule) => (rule.Enabled ? "" : "– ") + (rule.Name.Length > 0 ? rule.Name : Loc.UnnamedRule);

    private void LoadEditor()
    {
        if (_loading) return;
        SortRule? rule = Selected;
        _editor.IsEnabled = rule is not null;
        _loading = true;
        _enabled.IsChecked = rule?.Enabled ?? false;
        _name.Text = rule?.Name ?? "";
        _extensions.Text = rule?.Extensions ?? "";
        _pattern.Text = rule?.NamePattern ?? "";
        _kind.SelectedIndex = (int)(rule?.Kind ?? ItemKindFilter.Any);
        _category.SelectedIndex = (int)(rule?.Category ?? ItemCategory.None);
        _days.Text = rule is null ? "" : rule.OlderThanDays.ToString();
        int target = rule is null ? 0 : _targets.FindIndex(t => t.Fence.Id == rule.TargetFence && (t.Tab.Id == rule.TargetTab || rule.TargetTab == Guid.Empty)) + 1;
        _target.SelectedIndex = target;
        _loading = false;
    }

    private void StoreEditor()
    {
        if (_loading || Selected is not { } rule) return;
        rule.Enabled = _enabled.IsChecked == true;
        rule.Name = _name.Text.Trim();
        rule.Extensions = _extensions.Text.Trim();
        rule.NamePattern = _pattern.Text.Trim();
        rule.Kind = (ItemKindFilter)Math.Max(0, _kind.SelectedIndex);
        rule.Category = (ItemCategory)Math.Max(0, _category.SelectedIndex);
        // At most a hundred years; a longer age matches nothing anyway.
        rule.OlderThanDays = int.TryParse(_days.Text.Trim(), out int days) && days > 0 ? Math.Min(days, SortRule.MaxOlderThanDays) : 0;
        if (_target.SelectedIndex > 0)
        {
            var target = _targets[_target.SelectedIndex - 1];
            rule.TargetFence = target.Fence.Id;
            rule.TargetTab = target.Tab.Id;
        }
        else
        {
            rule.TargetFence = Guid.Empty;
            rule.TargetTab = Guid.Empty;
        }
        _loading = true;
        _list.Items[_list.SelectedIndex] = ListLabel(rule);
        _loading = false;
    }

    private void AddRule()
    {
        _rules.Add(new SortRule { Name = Loc.NewRule });
        RefreshList(_rules.Count - 1);
        _name.Focus();
        _name.SelectAll();
    }

    private void DeleteRule()
    {
        int index = _list.SelectedIndex;
        if (index < 0) return;
        _rules.RemoveAt(index);
        RefreshList(Math.Min(index, _rules.Count - 1));
    }

    private void MoveRule(int direction)
    {
        int index = _list.SelectedIndex;
        int target = index + direction;
        if (index < 0 || target < 0 || target >= _rules.Count) return;
        (_rules[index], _rules[target]) = (_rules[target], _rules[index]);
        RefreshList(target);
    }
}

/// <summary>General settings; OK hands a changed copy back.</summary>
internal sealed class SettingsWindow : Window
{
    public SettingsWindow(LayoutSettings current, Action<LayoutSettings> apply, Action separateAppsAndGames)
    {
        Title = Loc.SettingsTitle;
        Background = new SolidColorBrush(Color.FromRgb(12, 14, 18));
        Foreground = new SolidColorBrush(Color.FromRgb(184, 190, 200));
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var autostart = new CheckBox { Content = Loc.StartWithWindows, IsChecked = Autostart.IsEnabled, Margin = new Thickness(0, 0, 0, 8) };
        var doubleClick = new CheckBox { Content = Loc.DoubleClickHides, IsChecked = current.QuickHideOnDoubleClick, Margin = new Thickness(0, 0, 0, 8) };
        var grid = new CheckBox { Content = Loc.SnapToGrid, IsChecked = current.SnapToGrid, Margin = new Thickness(0, 0, 0, 8) };
        var rules = new CheckBox { Content = Loc.ApplyRulesToNew, IsChecked = current.ApplyRulesToNewItems, Margin = new Thickness(0, 0, 0, 8) };
        var categories = new CheckBox { Content = Loc.AutoCategories, IsChecked = current.AutoCategorizeAppsAndGames, Margin = new Thickness(0, 0, 0, 8) };
        var oled = new CheckBox { Content = Loc.OledMode, IsChecked = current.OledMode, Margin = new Thickness(0, 10, 0, 8) };
        categories.Content = new TextBlock { Text = Loc.AutoCategories, TextWrapping = TextWrapping.Wrap, MaxWidth = 375 };
        oled.Content = new TextBlock { Text = Loc.OledMode, TextWrapping = TextWrapping.Wrap, MaxWidth = 375 };
        var separate = new Button { Content = Loc.SeparateAppsAndGames, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 6, 0, 0) };
        separate.Click += (_, _) => { separateAppsAndGames(); categories.IsChecked = true; };

        var data = new Button { Content = Loc.OpenDataFolder, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 14, 0, 0) };
        data.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Log.DataFolder}\"") { UseShellExecute = true });

        var ok = new Button { Content = Loc.Ok, IsDefault = true };
        var cancel = new Button { Content = Loc.Cancel, IsCancel = true };
        // IsCancel closes only modal dialogs; this window is not modal.
        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) =>
        {
            try
            {
                if (autostart.IsChecked != Autostart.IsEnabled) Autostart.Set(autostart.IsChecked == true);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Log.Write("Changing the autostart entry failed: " + ex.Message);
            }
            apply(new LayoutSettings
            {
                IconSize = current.IconSize,
                QuickHideOnDoubleClick = doubleClick.IsChecked == true,
                SnapToGrid = grid.IsChecked == true,
                ApplyRulesToNewItems = rules.IsChecked == true,
                AutoCategorizeAppsAndGames = categories.IsChecked == true,
                OledMode = oled.IsChecked == true,
            });
            Close();
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        foreach (CheckBox option in new[] { autostart, doubleClick, grid, rules, categories, oled }) option.Foreground = Foreground;
        foreach (Button button in new[] { data, separate, ok, cancel }) { button.Background = new SolidColorBrush(Color.FromRgb(24, 27, 32)); button.Foreground = Foreground; button.BorderBrush = new SolidColorBrush(Color.FromRgb(48, 51, 56)); }
        root.Children.Add(autostart);
        root.Children.Add(doubleClick);
        root.Children.Add(grid);
        root.Children.Add(rules);
        root.Children.Add(categories);
        root.Children.Add(separate);
        root.Children.Add(oled);
        root.Children.Add(new TextBlock { Text = Loc.OledExplanation, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        root.Children.Add(data);
        root.Children.Add(new TextBlock { Text = $"{Loc.AppName} {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}", Opacity = 0.6, Margin = new Thickness(0, 14, 0, 0) });
        root.Children.Add(DialogParts.Buttons(ok, cancel));
        Content = root;
    }
}
