using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Core.Storage;
using NaxFolders.Native;
using NaxFolders.Services;

namespace NaxFolders.Views;

/// <summary>Builds the small dialogs in code, with consistent Windows 11 dark-mode styling and spacing everywhere.</summary>
internal static class DialogParts
{
    public static readonly SolidColorBrush WindowBackground = new(Color.FromRgb(16, 18, 22));
    public static readonly SolidColorBrush WindowForeground = new(Color.FromRgb(218, 222, 230));
    private static ResourceDictionary? _darkStyles;

    public static void ApplyDarkTheme(Window window)
    {
        window.Background = WindowBackground;
        window.Foreground = WindowForeground;
        _darkStyles ??= (ResourceDictionary)XamlReader.Parse(DarkStylesXaml);
        window.Resources.MergedDictionaries.Add(_darkStyles);
        window.SourceInitialized += (_, _) => Win32.EnableDarkTitleBar(new WindowInteropHelper(window).Handle);
    }

    public static Window Window(string title, double width)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
            Topmost = true,
        };
        ApplyDarkTheme(window);
        return window;
    }

    public static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 3) };

    public static StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (Button button in buttons)
        {
            button.MinWidth = 88;
            button.Margin = new Thickness(8, 0, 0, 0);
            button.Padding = new Thickness(10, 4, 10, 4);
            panel.Children.Add(button);
        }
        return panel;
    }

    private const string DarkStylesXaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="SurfaceBrush" Color="#181C23" />
          <SolidColorBrush x:Key="SurfaceHoverBrush" Color="#242A35" />
          <SolidColorBrush x:Key="SurfacePressedBrush" Color="#2E3644" />
          <SolidColorBrush x:Key="BorderBrushDark" Color="#343B48" />
          <SolidColorBrush x:Key="TextBrushDark" Color="#DADEE6" />
          <SolidColorBrush x:Key="MutedTextBrushDark" Color="#8C95A6" />
          <SolidColorBrush x:Key="AccentBrushDark" Color="#3A6EA5" />

          <Style TargetType="CheckBox">
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
          </Style>

          <Style TargetType="TextBox">
            <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="CaretBrush" Value="{StaticResource TextBrushDark}" />
            <Setter Property="BorderBrush" Value="{StaticResource BorderBrushDark}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="5,3" />
          </Style>

          <Style TargetType="ListBox">
            <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="BorderBrush" Value="{StaticResource BorderBrushDark}" />
            <Setter Property="BorderThickness" Value="1" />
          </Style>

          <Style TargetType="ListBoxItem">
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="Padding" Value="6,4" />
            <Style.Triggers>
              <Trigger Property="IsSelected" Value="True">
                <Setter Property="Background" Value="{StaticResource AccentBrushDark}" />
                <Setter Property="Foreground" Value="White" />
              </Trigger>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter Property="Background" Value="{StaticResource SurfaceHoverBrush}" />
              </Trigger>
            </Style.Triggers>
          </Style>

          <Style TargetType="ComboBox">
            <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="BorderBrush" Value="{StaticResource BorderBrushDark}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="6,4" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ComboBox">
                  <Grid>
                    <ToggleButton x:Name="ToggleButton"
                                  Focusable="False"
                                  IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}"
                                  ClickMode="Press">
                      <ToggleButton.Template>
                        <ControlTemplate TargetType="ToggleButton">
                          <Border x:Name="Border" Background="{StaticResource SurfaceBrush}" BorderBrush="{StaticResource BorderBrushDark}" BorderThickness="1" CornerRadius="3">
                            <Grid>
                              <Grid.ColumnDefinitions>
                                <ColumnDefinition />
                                <ColumnDefinition Width="22" />
                              </Grid.ColumnDefinitions>
                              <Path Grid.Column="1" HorizontalAlignment="Center" VerticalAlignment="Center" Data="M 0 0 L 4 4 L 8 0 Z" Fill="{StaticResource TextBrushDark}" />
                            </Grid>
                          </Border>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                              <Setter TargetName="Border" Property="Background" Value="{StaticResource SurfaceHoverBrush}" />
                            </Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </ToggleButton.Template>
                    </ToggleButton>
                    <ContentPresenter IsHitTestVisible="False"
                                      Content="{TemplateBinding SelectionBoxItem}"
                                      ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                      Margin="8,4,24,4"
                                      VerticalAlignment="Center"
                                      HorizontalAlignment="Left" />
                    <Popup x:Name="Popup" Placement="Bottom" IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
                      <Border MinWidth="{TemplateBinding ActualWidth}" MaxHeight="240" Background="{StaticResource SurfaceBrush}" BorderBrush="{StaticResource BorderBrushDark}" BorderThickness="1" CornerRadius="3">
                        <ScrollViewer SnapsToDevicePixels="True">
                          <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Contained" />
                        </ScrollViewer>
                      </Border>
                    </Popup>
                  </Grid>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="ComboBoxItem">
            <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="Padding" Value="8,5" />
            <Style.Triggers>
              <Trigger Property="IsHighlighted" Value="True">
                <Setter Property="Background" Value="{StaticResource AccentBrushDark}" />
                <Setter Property="Foreground" Value="White" />
              </Trigger>
            </Style.Triggers>
          </Style>

          <Style TargetType="Button">
            <Setter Property="Background" Value="{StaticResource SurfaceBrush}" />
            <Setter Property="Foreground" Value="{StaticResource TextBrushDark}" />
            <Setter Property="BorderBrush" Value="{StaticResource BorderBrushDark}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="Border" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="3" Padding="{TemplateBinding Padding}">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Border" Property="Background" Value="{StaticResource SurfaceHoverBrush}" />
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="Border" Property="Background" Value="{StaticResource SurfacePressedBrush}" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter TargetName="Border" Property="Opacity" Value="0.5" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;
}

/// <summary>Asks for one line of text.</summary>
internal static class InputDialog
{
    public static string? Ask(string title, string prompt, string initial)
    {
        Window window = DialogParts.Window(title, 380);
        var box = new TextBox { Text = initial, Padding = new Thickness(5, 3, 5, 3) };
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

    public RulesWindow(DesktopLayout layout, Action<List<SortRule>, bool, bool> apply)
    {
        Title = Loc.RulesTitle;
        Width = 760;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        DialogParts.ApplyDarkTheme(this);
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
            apply(LayoutJson.Clone(_rules), applyToNew.IsChecked == true, false);
            Close();
        };
        sort.Click += (_, _) => apply(LayoutJson.Clone(_rules), applyToNew.IsChecked == true, true);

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
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 3, 8, 3) };
        button.Click += (_, _) => action();
        return button;
    }

    private void AddField(string label, Control control)
    {
        _editor.Children.Add(DialogParts.Label(label));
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
    public SettingsWindow(LayoutSettings current, Action<LayoutSettings> apply, Func<bool> separateAppsAndGames)
    {
        Title = Loc.SettingsTitle;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        DialogParts.ApplyDarkTheme(this);

        var (fadeDefault, hideDefault) = OledProtection.NormalizeDelays(current.OledFadeSeconds, current.OledHideSeconds);
        var autostart = new CheckBox { Content = Loc.StartWithWindows, IsChecked = Autostart.IsEnabled, Margin = new Thickness(0, 0, 0, 8) };
        var doubleClick = new CheckBox { Content = Loc.DoubleClickHides, IsChecked = current.QuickHideOnDoubleClick, Margin = new Thickness(0, 0, 0, 8) };
        var rules = new CheckBox { Content = Loc.ApplyRulesToNew, IsChecked = current.ApplyRulesToNewItems, Margin = new Thickness(0, 0, 0, 8) };
        var categories = new CheckBox { IsChecked = current.AutoCategorizeAppsAndGames, Margin = new Thickness(0, 0, 0, 8) };
        var oled = new CheckBox { IsChecked = current.OledMode, Margin = new Thickness(0, 10, 0, 8) };
        categories.Content = new TextBlock { Text = Loc.AutoCategories, TextWrapping = TextWrapping.Wrap, MaxWidth = 375 };
        oled.Content = new TextBlock { Text = Loc.OledMode, TextWrapping = TextWrapping.Wrap, MaxWidth = 375 };
        var separate = new Button { Content = Loc.SeparateAppsAndGames, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 6, 0, 0) };
        separate.Click += (_, _) => { if (separateAppsAndGames()) categories.IsChecked = true; };

        var fadeBox = new TextBox { Text = fadeDefault.ToString(), Width = 72 };
        var hideBox = new TextBox { Text = hideDefault.ToString(), Width = 72 };
        var oledTiming = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 2, 0, 8), IsEnabled = current.OledMode };
        oledTiming.Children.Add(new TextBlock { Text = Loc.OledFadeAfter + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        oledTiming.Children.Add(fadeBox);
        oledTiming.Children.Add(new TextBlock { Text = Loc.OledHideAfter + ":", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
        oledTiming.Children.Add(hideBox);
        oled.Click += (_, _) => oledTiming.IsEnabled = oled.IsChecked == true;

        var data = new Button { Content = Loc.OpenDataFolder, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 14, 0, 0) };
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
            int fadeSeconds = int.TryParse(fadeBox.Text.Trim(), out int parsedFade) ? parsedFade : fadeDefault;
            int hideSeconds = int.TryParse(hideBox.Text.Trim(), out int parsedHide) ? parsedHide : hideDefault;
            (fadeSeconds, hideSeconds) = OledProtection.NormalizeDelays(fadeSeconds, hideSeconds);
            apply(new LayoutSettings
            {
                IconSize = current.IconSize,
                QuickHideOnDoubleClick = doubleClick.IsChecked == true,
                SnapToGrid = current.SnapToGrid,
                ApplyRulesToNewItems = rules.IsChecked == true,
                AutoCategorizeAppsAndGames = categories.IsChecked == true,
                OledMode = oled.IsChecked == true,
                OledFadeSeconds = fadeSeconds,
                OledHideSeconds = hideSeconds,
            });
            Close();
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(autostart);
        root.Children.Add(doubleClick);
        root.Children.Add(rules);
        root.Children.Add(categories);
        root.Children.Add(separate);
        root.Children.Add(oled);
        root.Children.Add(oledTiming);
        root.Children.Add(new TextBlock { Text = Loc.OledExplanation, TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        root.Children.Add(data);
        root.Children.Add(new TextBlock { Text = $"{Loc.AppName} {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}", Opacity = 0.6, Margin = new Thickness(0, 14, 0, 0) });
        root.Children.Add(DialogParts.Buttons(ok, cancel));
        Content = root;
    }
}
