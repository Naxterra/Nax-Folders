using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NaxFolders.Core.Layout;
using NaxFolders.Core.Model;
using NaxFolders.Native;
using NaxFolders.Services;

namespace NaxFolders.Views;

/// <summary>A fence on the desktop: a title bar with tabs, a scrolling area of icons, roll-up and resize edges.</summary>
internal sealed class FenceView : Border
{
    public const double HeaderHeight = 30;
    private const double ResizeEdge = 8;
    private const double ResizeCorner = 14;
    private static readonly ControlTemplate TransparentThumb = CreateThumbTemplate();

    private readonly DesktopController _controller;
    private readonly DesktopSurface _surface;
    private readonly Grid _header;
    private readonly ScrollViewer _scroller;
    private readonly WrapPanel _panel;
    private readonly Canvas _overlay;
    private readonly Rectangle _marker;
    private readonly DispatcherTimer _collapseTimer;
    private readonly Brush _foreground;
    private readonly List<IconTile> _tiles = [];
    private Point? _moveStart;
    private Point _rectStart;
    private bool _moved;
    private DependencyObject? _pressedPart;
    private bool _hoverExpanded;
    private TextBox? _titleEditor;
    private TextBlock? _hint;
    private readonly bool _light;

    // The full height while resizing; the placement itself only changes when the controller commits.
    private double _fullHeight;

    public Fence Fence { get; }
    public FenceTab Tab { get; }
    public FencePlacement Placement { get; }

    /// <summary>The folder a portal tab shows right now, or null for an items tab.</summary>
    public string? PortalPath { get; }

    public IReadOnlyList<IconTile> Tiles => _tiles;

    public FenceView(DesktopController controller, DesktopSurface surface, Fence fence, FencePlacement placement)
    {
        _controller = controller;
        _surface = surface;
        Fence = fence;
        Tab = fence.CurrentTab;
        Placement = placement;
        PortalPath = Tab.Kind == TabKind.Portal ? controller.PortalBrowsePath(Tab) : null;
        _fullHeight = placement.Height;

        Color baseColor = (Color)ColorConverter.ConvertFromString(fence.Color);
        bool light = (0.299 * baseColor.R + 0.587 * baseColor.G + 0.114 * baseColor.B) / 255 > 0.6;
        _light = light;
        _foreground = light ? new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24)) : Brushes.White;
        Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(fence.Opacity * 255), baseColor.R, baseColor.G, baseColor.B));
        BorderBrush = new SolidColorBrush(light ? Color.FromArgb(0x40, 0, 0, 0) : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        AllowDrop = true;
        ClipToBounds = false;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _header = BuildHeader(light);
        root.Children.Add(_header);

        int iconSize = controller.IconSizeFor(fence);
        Size cell = IconTile.CellSize(iconSize);
        _panel = new WrapPanel { ItemWidth = cell.Width, ItemHeight = double.NaN, Margin = new Thickness(4, 2, 4, 4) };
        _scroller = new ScrollViewer
        {
            Content = _panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        Grid.SetRow(_scroller, 1);
        root.Children.Add(_scroller);

        _overlay = new Canvas { IsHitTestVisible = false };
        Grid.SetRow(_overlay, 1);
        _marker = new Rectangle { Width = 3, Fill = new SolidColorBrush(Color.FromRgb(0x6F, 0xA8, 0xFF)), RadiusX = 1.5, RadiusY = 1.5, Visibility = Visibility.Collapsed };
        _overlay.Children.Add(_marker);
        root.Children.Add(_overlay);

        FillItems(iconSize);
        if (_hint is not null)
        {
            // Outside the wrap panel, whose fixed item width would break the hint into single words.
            Grid.SetRow(_hint, 1);
            root.Children.Add(_hint);
        }
        AddResizeEdges(root);
        Child = root;

        _scroller.ScrollChanged += (_, e) => controller.ScrollOffsets[Tab.Id] = e.VerticalOffset;
        Loaded += (_, _) =>
        {
            if (controller.ScrollOffsets.TryGetValue(Tab.Id, out double offset)) _scroller.ScrollToVerticalOffset(offset);
        };

        _collapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!IsMouseOver && _titleEditor is null) SetHoverExpanded(false);
        };
        ApplyRolledState();
    }

    private Grid BuildHeader(bool light)
    {
        var header = new Grid
        {
            Background = new SolidColorBrush(light ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            Cursor = Cursors.SizeAll,
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (PortalPath is not null && _controller.PortalCanGoBack(Tab))
        {
            var back = new TextBlock
            {
                Text = "‹",
                FontSize = 18,
                Foreground = _foreground,
                Margin = new Thickness(8, 0, 4, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = Loc.Back,
                Tag = "back",
            };
            header.Children.Add(back);
        }

        FrameworkElement title;
        if (Fence.Tabs.Count == 1)
        {
            title = new TextBlock
            {
                Text = TitleOf(Tab),
                Foreground = _foreground,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
            };
        }
        else
        {
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(4, 0, 4, 0) };
            for (int index = 0; index < Fence.Tabs.Count; index++)
            {
                bool active = index == Fence.ActiveTab;
                var label = new TextBlock
                {
                    Text = TitleOf(Fence.Tabs[index]),
                    Foreground = _foreground,
                    Opacity = active ? 1 : 0.6,
                    FontSize = 12.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 140,
                };
                var tabBorder = new Border
                {
                    Child = label,
                    Padding = new Thickness(8, 0, 8, 0),
                    BorderThickness = new Thickness(0, 0, 0, active ? 2 : 0),
                    BorderBrush = _foreground,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Tag = index,
                };
                tabs.Children.Add(tabBorder);
            }
            title = tabs;
        }
        Grid.SetColumn(title, 1);
        header.Children.Add(title);

        header.MouseLeftButtonDown += OnHeaderDown;
        header.MouseMove += OnHeaderMove;
        header.MouseLeftButtonUp += OnHeaderUp;
        header.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            _controller.ShowFenceMenu(this, _surface.ScreenPointOf(e));
        };
        return header;
    }

    private string TitleOf(FenceTab tab)
    {
        if (tab.Kind == TabKind.Portal && tab == Tab && PortalPath is not null && _controller.PortalCanGoBack(tab))
            return System.IO.Path.GetFileName(PortalPath.TrimEnd('\\')) is { Length: > 0 } name ? name : PortalPath;
        if (tab.Title.Length > 0) return tab.Title;
        return tab.Kind == TabKind.Portal && tab.FolderPath is not null ? System.IO.Path.GetFileName(tab.FolderPath.TrimEnd('\\')) : Loc.DefaultFenceTitle;
    }

    private void FillItems(int iconSize)
    {
        IReadOnlyList<ShellEntry>? entries = _controller.EntriesOf(this);
        if (entries is null)
        {
            _hint = Hint(Loc.FolderUnavailable);
            return;
        }
        if (entries.Count == 0 && Tab.Kind == TabKind.Items) _hint = Hint(Loc.EmptyFence);
        foreach (ShellEntry entry in entries)
        {
            IconTile tile = _controller.CreateTile(entry, this, iconSize, _foreground, _surface);
            tile.LabelShadow = !_light;
            _tiles.Add(tile);
            _panel.Children.Add(tile);
        }
    }

    private TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = _foreground,
        Opacity = 0.55,
        FontSize = 12,
        Margin = new Thickness(8, 12, 8, 8),
        TextWrapping = TextWrapping.Wrap,
        IsHitTestVisible = false,
    };

    private void OnHeaderDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_titleEditor is not null) return;
        if (e.ClickCount == 2)
        {
            _moveStart = null;
            _controller.ToggleRoll(Fence);
            return;
        }
        _moveStart = e.GetPosition(_surface.Root);
        _rectStart = new Point(Canvas.GetLeft(this), Canvas.GetTop(this));
        _moved = false;
        // Remembered now, because while the header holds the mouse capture the release no longer tells which part was hit.
        _pressedPart = e.OriginalSource as DependencyObject;
        _header.CaptureMouse();
    }

    private void OnHeaderMove(object sender, MouseEventArgs e)
    {
        if (_moveStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        Point now = e.GetPosition(_surface.Root);
        Vector delta = now - start;
        if (!_moved && Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3) return;
        _moved = true;
        Point origin = _surface.Origin;
        var moving = new RectD(_rectStart.X + delta.X + origin.X, _rectStart.Y + delta.Y + origin.Y, ActualWidth, ActualHeight);
        RectD snapped = Snapping.SnapMove(moving, _controller.OtherFenceRects(_surface, Fence.Id), _surface.Monitor.WorkAreaDip, threshold: 12, gap: 8);
        Canvas.SetLeft(this, snapped.X - origin.X);
        Canvas.SetTop(this, snapped.Y - origin.Y);
    }

    private void OnHeaderUp(object sender, MouseButtonEventArgs e)
    {
        if (_moveStart is null) return;
        _moveStart = null;
        _header.ReleaseMouseCapture();
        e.Handled = true;
        if (_moved)
        {
            _controller.CommitFenceRect(Fence, _surface, CurrentRect(), _surface.ScreenPointOf(e));
            return;
        }
        // A click without moving: a tab or the back arrow.
        for (DependencyObject? element = _pressedPart; element is not null && element != _header; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { Tag: int index })
            {
                _controller.SetActiveTab(Fence, index);
                return;
            }
            if (element is FrameworkElement { Tag: "back" })
            {
                _controller.PortalBack(Tab);
                return;
            }
        }
    }

    /// <summary>The fence's rectangle relative to its monitor, with the full height even while rolled up.</summary>
    private RectD CurrentRect()
    {
        Point origin = _surface.Origin;
        return new RectD(Canvas.GetLeft(this) + origin.X, Canvas.GetTop(this) + origin.Y, Width, _fullHeight);
    }

    private void AddResizeEdges(Grid root)
    {
        // Left, top, right, bottom and the four corners.
        (HorizontalAlignment H, VerticalAlignment V, Cursor Cursor, int Dx, int Dy)[] edges =
        [
            (HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE, -1, 0),
            (HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE, 1, 0),
            (HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS, 0, 1),
            (HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS, 0, -1),
            (HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, -1, 1),
            (HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, 1, 1),
            (HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, -1, -1),
            (HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, 1, -1),
        ];
        foreach (var (h, v, cursor, dx, dy) in edges)
        {
            var thumb = new Thumb
            {
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Width = h == HorizontalAlignment.Stretch ? double.NaN : dx != 0 && dy != 0 ? ResizeCorner : ResizeEdge,
                Height = v == VerticalAlignment.Stretch ? double.NaN : dx != 0 && dy != 0 ? ResizeCorner : ResizeEdge,
                Cursor = cursor,
                Template = TransparentThumb,
            };
            Grid.SetRowSpan(thumb, 2);
            // The top edge and corners must not cover the title bar's drag area too much.
            if (dy == -1) thumb.Height = dx == 0 ? 3 : 6;
            thumb.DragDelta += (_, e) => ResizeBy(dx, dy, e.HorizontalChange, e.VerticalChange);
            thumb.DragCompleted += (_, _) => _controller.CommitFenceRect(Fence, _surface, CurrentRect(), null);
            root.Children.Add(thumb);
        }
    }

    private static ControlTemplate CreateThumbTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        template.Seal();
        return template;
    }

    private void ResizeBy(int dx, int dy, double changeX, double changeY)
    {
        double left = Canvas.GetLeft(this), top = Canvas.GetTop(this), width = Width, height = _fullHeight;
        if (dx == 1) width = Math.Max(MonitorSetup.MinFenceWidth, width + changeX);
        if (dx == -1)
        {
            double newWidth = Math.Max(MonitorSetup.MinFenceWidth, width - changeX);
            left += width - newWidth;
            width = newWidth;
        }
        if (Placement.RolledUp && !_hoverExpanded) dy = 0;
        if (dy == 1) height = Math.Max(MonitorSetup.MinFenceHeight, height + changeY);
        if (dy == -1)
        {
            double newHeight = Math.Max(MonitorSetup.MinFenceHeight, height - changeY);
            top += height - newHeight;
            height = newHeight;
        }
        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
        Width = width;
        _fullHeight = height;
        if (!Placement.RolledUp || _hoverExpanded) Height = height;
    }

    private void ApplyRolledState()
    {
        Width = Placement.Width;
        bool collapsed = Placement.RolledUp && !_hoverExpanded;
        Height = collapsed ? HeaderHeight + 2 : _fullHeight;
        _scroller.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Panel.SetZIndex(this, _hoverExpanded ? 50 : 10);
    }

    public void SetHoverExpanded(bool expanded)
    {
        if (_hoverExpanded == expanded) return;
        _hoverExpanded = expanded;
        ApplyRolledState();
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        _collapseTimer.Stop();
        if (Placement.RolledUp && Fence.ExpandOnHover && _moveStart is null) SetHoverExpanded(true);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverExpanded) _collapseTimer.Start();
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        _collapseTimer.Stop();
        if (Placement.RolledUp) SetHoverExpanded(true);
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        HideMarker();
        if (_hoverExpanded) _collapseTimer.Start();
    }

    /// <summary>The position in the tab's item list a drop at this point goes to.</summary>
    public int InsertIndexAt(Point inFence)
    {
        for (int index = 0; index < _tiles.Count; index++)
        {
            IconTile tile = _tiles[index];
            Point topLeft = tile.TranslatePoint(new Point(0, 0), this);
            double bottom = topLeft.Y + tile.ActualHeight;
            if (inFence.Y < topLeft.Y) return index;
            if (inFence.Y < bottom && inFence.X < topLeft.X + tile.ActualWidth / 2) return index;
        }
        return _tiles.Count;
    }

    /// <summary>Shows where a drop would insert the items.</summary>
    public void ShowMarker(int index)
    {
        if (Tab.Kind != TabKind.Items)
        {
            HideMarker();
            return;
        }
        Point at;
        double height;
        if (_tiles.Count == 0)
        {
            at = new Point(6, 6);
            height = 40;
        }
        else if (index < _tiles.Count)
        {
            at = _tiles[index].TranslatePoint(new Point(-2, 0), _overlay);
            height = _tiles[index].ActualHeight;
        }
        else
        {
            IconTile last = _tiles[^1];
            at = last.TranslatePoint(new Point(last.ActualWidth + 1, 0), _overlay);
            height = last.ActualHeight;
        }
        Canvas.SetLeft(_marker, at.X);
        Canvas.SetTop(_marker, at.Y);
        _marker.Height = height;
        _marker.Visibility = Visibility.Visible;
    }

    public void HideMarker() => _marker.Visibility = Visibility.Collapsed;

    /// <summary>Replaces the title with an editor for the active tab's name.</summary>
    public void BeginTitleEdit()
    {
        if (_titleEditor is not null) return;
        SetHoverExpanded(true);
        _titleEditor = new TextBox
        {
            Text = Tab.Title,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };
        Grid.SetColumn(_titleEditor, 1);
        _header.Children.Add(_titleEditor);
        void End(bool commit)
        {
            if (_titleEditor is null) return;
            string text = _titleEditor.Text.Trim();
            _header.Children.Remove(_titleEditor);
            _titleEditor = null;
            if (commit && text != Tab.Title) _controller.RenameTab(Fence, Tab, text);
        }
        _titleEditor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) End(commit: true);
            else if (e.Key == Key.Escape) End(commit: false);
        };
        _titleEditor.LostKeyboardFocus += (_, _) => End(commit: true);
        _titleEditor.Loaded += (_, _) =>
        {
            _titleEditor?.Focus();
            _titleEditor?.SelectAll();
        };
    }
}
